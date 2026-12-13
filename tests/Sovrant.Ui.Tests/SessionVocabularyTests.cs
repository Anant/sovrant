using Sovrant.Api.Ui;
using Sovrant.Desktop.ViewModels;
using Sovrant.Runtime.Session;
using Xunit;
using DesktopKinds = Sovrant.Desktop.ViewModels.SessionKindDisplay;
using WebKinds = Sovrant.Web.Services.SessionKindDisplay;

namespace Sovrant.Ui.Tests;

/// <summary>
/// Phase 154: the rail, the project Sessions tab and Home &gt; Activity are three views of one session item model, so a kind
/// must look the same in all of them, on Web and on Desktop. The icon, label and status words are defined once per frontend.
/// </summary>
public sealed class SessionVocabularyTests
{
    public static TheoryData<string> Kinds => new(SessionKind.All.ToArray());

    [Theory]
    [MemberData(nameof(Kinds))]
    public void WebAndDesktop_UseTheSameIconAndLabelForEveryKind(string kind)
    {
        Assert.Equal(WebKinds.Icon(kind), DesktopKinds.Icon(kind));
        Assert.Equal(WebKinds.Label(kind), DesktopKinds.Label(kind));
    }

    [Fact]
    public void EachKindHasItsOwnIcon_ExceptTeamAndSwarm_WhichShareOne()
    {
        Assert.Equal(IconNames.Chat, DesktopKinds.Icon(SessionKind.Chat));
        Assert.Equal(IconNames.Agents, DesktopKinds.Icon(SessionKind.Agent));
        Assert.Equal(IconNames.Workflow, DesktopKinds.Icon(SessionKind.Workflow));
        Assert.Equal(DesktopKinds.Icon(SessionKind.Team), DesktopKinds.Icon(SessionKind.Swarm));
        Assert.NotEqual(DesktopKinds.Icon(SessionKind.Team), DesktopKinds.Icon(SessionKind.Chat));
    }

    [Fact]
    public void RunStatusWords_AreHumanLabels()
    {
        Assert.Equal("Needs review", DesktopKinds.StatusLabel(SessionRunStatus.Waiting));
        Assert.All(SessionRunStatus.All, s => Assert.False(string.IsNullOrWhiteSpace(DesktopKinds.StatusLabel(s))));
    }

    [Fact]
    public void ActivityRow_OffersPrivacyOnlyOnYourOwnChats()
    {
        HistoryRow Row(string icon, bool isOwn, bool isPrivate) =>
            new("s", "T", icon, "Chat", "No project", "—", isPrivate, "Today", IsOwn: isOwn);

        Assert.True(Row(IconNames.Chat, isOwn: true, isPrivate: true).CanTogglePrivacy);
        Assert.Equal("Make public", Row(IconNames.Chat, true, true).PrivacyText);
        Assert.Equal("Make private", Row(IconNames.Chat, true, false).PrivacyText);
        Assert.False(Row(IconNames.Chat, isOwn: false, isPrivate: false).CanTogglePrivacy);     // someone else's public chat
        Assert.False(Row(IconNames.Agents, isOwn: true, isPrivate: false).CanTogglePrivacy);    // a run sets its privacy on its own page
    }
}
