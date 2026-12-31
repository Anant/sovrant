using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Sovrant.Desktop.Adapters;
using Sovrant.Desktop.ViewModels;
using Sovrant.Desktop.Views.Shared;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Permissions;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Phase 161: the command card and the list of remembered approvals.</summary>
public sealed class CommandApprovalUiTests
{
    private static readonly JsonElement Input = JsonDocument.Parse("""{"command":"npm test"}""").RootElement;
    private static readonly CommandApprovalOptions Rememberable = new("npm test", null, null);

    private sealed class MemoryApprovals : IRememberedApprovalService
    {
        private readonly List<RememberedApprovalItem> _items = [new("1", RememberedApprovalKind.Command, "npm test", "One chat")];
        public Task<IReadOnlyList<RememberedApprovalItem>> ListAsync(string userId, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RememberedApprovalItem>>([.. _items]);
        public Task RevokeAsync(string userId, string approvalId, CancellationToken ct = default) { _items.RemoveAll(i => i.Id == approvalId); return Task.CompletedTask; }
        public Task<int> CountCommandsAsync(CancellationToken ct = default) => Task.FromResult(_items.Count);
    }

    [AvaloniaTheory]
    [InlineData(null, null, 4)]
    [InlineData(null, "npm test", 5)]
    [InlineData("Asked every time.", null, 2)]
    public void TheCard_OffersOnlyWhatIsPossible(string? cannotRemember, string? prefix, int buttons)
    {
        ConfirmationDecision? answer = null;
        var vm = new CommandQuestionViewModel(new("npm test", cannotRemember, prefix), a => answer = a);
        var window = new Window { Content = new CommandQuestionView { DataContext = vm } };
        window.Show();

        var shown = window.GetLogicalDescendants().OfType<Button>().Where(b => b.IsVisible).ToList();
        Assert.Equal(buttons, shown.Count);
        shown[^2].Command!.Execute(null); // the widest choice on offer, next to Decline
        Assert.Equal(cannotRemember is not null ? ConfirmationDecision.AllowOnce : prefix is null ? ConfirmationDecision.AllowForHour : ConfirmationDecision.AlwaysAllow, answer);
        window.Close();
    }

    [AvaloniaFact]
    public void OnDesktop_ACommandAlreadyListed_GetsAWorkingCard()
    {
        var message = new MessageViewModel { Role = "assistant" };
        message.AddToolUse("Bash", "1");
        var tool = Assert.Single(message.ToolUses);
        var card = new CommandQuestionView();
        card.Bind(Avalonia.StyledElement.DataContextProperty, new Avalonia.Data.Binding(nameof(ToolUseViewModel.CommandQuestion)) { Source = tool });
        var window = new Window { Content = card };
        window.Show();

        message.AddConfirmation(new("Bash", Input) { Command = Rememberable });

        Assert.Same(tool, Assert.Single(message.ToolUses));
        Assert.True(tool.IsPendingCommand);
        Assert.Same(tool.CommandQuestion, card.DataContext);
        Assert.NotNull(card.DataContext);
        window.Close();
    }

    [Fact]
    public async Task OnDesktop_TheAnswerReachesTheTool()
    {
        var handler = new DesktopConfirmationHandler();
        Assert.Equal(ConfirmationDecision.Deny, await handler.RequestCommandAsync("Bash", Input, Rememberable, TestContext.Current.CancellationToken));

        handler.ConfirmationRequested += request =>
        {
            var tool = new ToolUseViewModel { PendingRequest = request, IsPendingConfirmation = true };
            Assert.True(tool.IsPendingCommand);
            Assert.False(tool.IsPendingTool);
            tool.CommandQuestion!.AllowForChatCommand.Execute(null);
            Assert.False(tool.IsPendingCommand);
        };
        Assert.Equal(ConfirmationDecision.AllowForChat, await handler.RequestCommandAsync("Bash", Input, Rememberable, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OnWeb_ACommandQuestion_GoesOnlyToTheChatsOwner()
    {
        var handler = new Sovrant.Web.Adapters.BlazorConfirmationHandler();
        var bob = 0;
        using var a = handler.Subscribe("alice@example.com", () => "s-alice", r => r.Answer(ConfirmationDecision.AllowForHour));
        using var b = handler.Subscribe("bob@example.com", () => "s-bob", _ => bob++);

        using var session = SessionContext.Push(new SessionConfig { SessionId = "s-alice", OwnerUserId = "alice@example.com" });
        Assert.Equal(ConfirmationDecision.AllowForHour, await handler.RequestCommandAsync("Bash", Input, Rememberable, TestContext.Current.CancellationToken));
        Assert.Equal(0, bob);
    }

    [AvaloniaFact]
    public async Task Revoking_RemovesTheRow()
    {
        var vm = new RememberedApprovalsViewModel(new MemoryApprovals());
        await vm.LoadAsync();
        await vm.RevokeCommand.ExecuteAsync(Assert.Single(vm.Items));
        Assert.True(vm.IsEmpty);
    }
}
