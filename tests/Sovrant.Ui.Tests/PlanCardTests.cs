using Avalonia.Headless.XUnit;
using Sovrant.Desktop.ViewModels;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Ui.Tests;

/// <summary>Plans in a chat (Phase 152): the words both apps show, and approving, changing or refusing one on Desktop.</summary>
public sealed class PlanCardTests
{
    private static readonly PlanStep Read = new("Read", PlanStepState.Done, "4 files");
    private static readonly PlanStep Write = new("Write", PlanStepState.Running);
    private static readonly PlanStep Test = new("Test");

    [Fact]
    public void Progress_SaysHowFarThePlanIs()
    {
        Assert.Equal("Step 2 of 3", PlanCardText.Progress([Read, Write, Test], live: true));
        Assert.Equal("1 of 3 done", PlanCardText.Progress([Read, Write, Test], live: false));
        Assert.Equal("2 steps", PlanCardText.Progress([Test, Test], live: true));
        Assert.Equal("2 steps · done", PlanCardText.Progress([Read, Read], live: false));
        Assert.Equal("0 of 1 done", PlanCardText.Progress([Test with { State = PlanStepState.Failed }], live: false));
    }

    [AvaloniaFact]
    public void AStepLeftOpen_StopsRunningWhenTheReplyEnds()
    {
        var message = new MessageViewModel { Role = "assistant" };
        Assert.Null(message.PlanCard);
        message.StartStreaming();
        message.Plan = [Read, Write, Test];
        Assert.True(message.PlanCard!.Steps[1].IsRunning);

        message.CompleteStreaming(cutOff: true);

        Assert.True(message.PlanCard.Steps[1].IsWaiting);
        Assert.Equal("1 of 3 done", message.PlanCard.Progress);
    }

    [AvaloniaFact]
    public void APlan_IsApprovedAsItStands()
    {
        PlanAnswer? answer = null;
        var card = new PlanQuestionViewModel(new(["Read", "Fix"]), a => answer = a);
        Assert.Equal("2 steps · needs your approval", card.Subtitle);

        card.ApproveCommand.Execute(null);

        Assert.True(answer!.Approved);
        Assert.Equal(["Read", "Fix"], answer.Steps);
    }

    [AvaloniaFact]
    public void Steps_CanBeChangedRemovedAndAdded()
    {
        PlanAnswer? answer = null;
        var card = new PlanQuestionViewModel(new(["Read", "Fix"]), a => answer = a);

        card.ToggleEditCommand.Execute(null);
        card.Edits[0].RemoveCommand.Execute(null);
        card.Edits[0].Text = "Fix it all";
        card.AddStepCommand.Execute(null);
        Assert.Equal("1 step · needs your approval", card.Subtitle); // The new one is still empty.
        card.Edits[1].Text = "Test";
        Assert.Equal([1, 2], card.Edits.Select(e => e.Number));
        card.ApproveCommand.Execute(null);

        Assert.Equal(["Fix it all", "Test"], answer!.Steps);
    }

    [AvaloniaFact]
    public void NoStepsLeft_CannotBeApproved_AndUndoBringsThemBack()
    {
        var card = new PlanQuestionViewModel(new(["Read"]), _ => { });

        card.ToggleEditCommand.Execute(null);
        card.Edits[0].Text = " ";
        Assert.False(card.ApproveCommand.CanExecute(null));

        card.ToggleEditCommand.Execute(null);
        Assert.True(card.ApproveCommand.CanExecute(null));
        Assert.Equal("1 step · needs your approval", card.Subtitle);
    }

    [AvaloniaFact]
    public void AnOpenPlan_GoesWhenTheReplyEnds()
    {
        var desktop = new MessageViewModel { Role = "assistant", IsExecutingTools = true };
        desktop.AddConfirmation(new("Plan", default) { Plan = new(["Read"]) });
        Assert.False(desktop.ShowRunningTools);
        desktop.CompleteStreaming(cutOff: true);
        Assert.Empty(desktop.ToolUses);

        var web = new Sovrant.Web.Components.Shared.ChatMessageModel { Role = "assistant" };
        web.ToolUses.Add(new() { ToolName = "Plan", IsPendingConfirmation = true, PendingRequest = new("Plan", default) { Plan = new(["Read"]) } });
        web.SetError("boom");
        Assert.Empty(web.ToolUses);
    }

    [AvaloniaFact]
    public void AnActionStillWaiting_LosesItsButtonsWhenTheReplyIsStopped()
    {
        var desktop = new MessageViewModel { Role = "assistant" };
        desktop.AddToolUse("Write", "1");
        desktop.AddConfirmation(new("Write", default));
        Assert.True(Assert.Single(desktop.ToolUses).IsPendingTool);
        desktop.CompleteStreaming(cutOff: true);
        desktop.UpdateToolResult("1", "Tool 'Write' was denied by the user.", isError: true);
        Assert.True(Assert.Single(desktop.ToolUses) is { IsPendingConfirmation: false, Status: "Stopped", IsStatusError: true });

        var web = new Sovrant.Web.Components.Shared.ChatMessageModel { Role = "assistant" };
        web.AddToolUse("Write", "1");
        web.ToolUses[0].IsPendingConfirmation = true;
        web.ToolUses[0].PendingRequest = new("Write", default);
        web.CompleteStreaming(cutOff: true);
        web.UpdateToolResult("1", "Tool 'Write' was denied by the user.", isError: true);
        Assert.True(Assert.Single(web.ToolUses) is { IsPendingConfirmation: false, Status: "Stopped", IsError: true });
    }

    [AvaloniaFact]
    public void OnDesktop_StoppingBeforeAnyText_SaysStopped()
    {
        var message = new MessageViewModel { Role = "assistant", IsThinking = true };
        message.CompleteStreaming(cutOff: true);
        Assert.True(message is { IsThinking: false, IsCutOff: false, Text: "[Stopped]" });
    }

    [AvaloniaFact]
    public async Task TheAnswer_ReachesTheAgent()
    {
        var person = new Sovrant.Desktop.Adapters.DesktopConfirmationHandler();
        Assert.Null(await person.RequestPlanAsync(new(["Read"]), default)); // No chat open.
        var message = new MessageViewModel { Role = "assistant" };
        person.ConfirmationRequested += message.AddConfirmation;

        var refused = person.RequestPlanAsync(new(["Read"]), default);
        var tool = Assert.Single(message.ToolUses);
        Assert.True(tool is { IsPendingPlan: true, IsPendingTool: false });
        tool.PlanQuestion!.DeclineCommand.Execute(null);
        Assert.False((await refused)!.Approved);
        Assert.Empty(message.ToolUses);

        var approved = person.RequestPlanAsync(new(["Read", "Fix"]), default);
        message.ToolUses[0].PlanQuestion!.ApproveCommand.Execute(null);
        Assert.Equal(["Read", "Fix"], (await approved)!.Steps);
        Assert.Empty(message.ToolUses);
    }
}
