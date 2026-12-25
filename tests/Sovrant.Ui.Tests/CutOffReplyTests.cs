using Avalonia.Headless.XUnit;
using Sovrant.Desktop.ViewModels;
using Sovrant.Web.Components.Shared;

namespace Sovrant.Ui.Tests;

/// <summary>What arrived of a reply stays readable when the rest never comes, in both apps.</summary>
public sealed class CutOffReplyTests
{
    [AvaloniaFact]
    public void A_Lost_Connection_Keeps_The_Text_And_Says_So()
    {
        var web = new ChatMessageModel { Role = "assistant" };
        web.AppendText("See **the do");
        web.SetError("boom");
        var desktop = new MessageViewModel { Role = "assistant" };
        desktop.AppendText("See **the do");
        desktop.SetError("boom");

        Assert.Equal("The reply stopped early", web.ErrorTitle);
        Assert.EndsWith("What arrived is kept above.", web.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal((web.ErrorTitle, web.ErrorMessage), (desktop.ErrorTitle, desktop.ErrorMessage));
        Assert.Equal(["See **the do**", "See **the do**"], [web.ShownText, desktop.ShownText]);
        Assert.True(web.IsComplete && desktop.IsComplete);
    }

    [AvaloniaFact]
    public void A_Failure_Before_The_First_Word_Does_Not_Mention_Text()
    {
        var web = new ChatMessageModel { Role = "assistant" };
        web.SetError("boom");
        var desktop = new MessageViewModel { Role = "assistant" };
        desktop.SetError("boom");

        Assert.Equal("Request failed", web.ErrorTitle);
        Assert.DoesNotContain("kept above", web.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal((web.ErrorTitle, web.ErrorMessage), (desktop.ErrorTitle, desktop.ErrorMessage));
    }

    [AvaloniaFact]
    public void Only_A_Reply_That_Did_Not_Finish_Is_Completed()
    {
        var stopped = new ChatMessageModel { Role = "assistant" };
        stopped.AppendText("a **bo");
        stopped.CompleteStreaming(cutOff: true);
        var finished = new ChatMessageModel { Role = "assistant" };
        finished.AppendText("5 *");
        finished.CompleteStreaming();
        finished.CompleteStreaming(cutOff: true);

        Assert.Equal("a **bo**", stopped.ShownText);
        Assert.Equal("a **bo", stopped.Text);
        Assert.Equal("5 *", finished.ShownText);
    }
}
