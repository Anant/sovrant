using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Sovrant.Api.Ui;
using Sovrant.Desktop.ViewModels;
using Sovrant.Desktop.Views;
using Sovrant.Web.Services;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Phase 160 — Help: the shared content, who sees what, and the Desktop page.</summary>
public sealed class HelpTests
{
    public static TheoryData<HelpSurface> Surfaces() => new() { HelpSurface.Web, HelpSurface.Desktop };

    [Theory]
    [MemberData(nameof(Surfaces))]
    public void EveryTask_OpensATopic_AndEveryIconIsKnown(HelpSurface surface)
    {
        var topics = HelpContent.Topics(surface, isAdmin: false);
        Assert.All(HelpContent.Tasks, task => Assert.Contains(topics, t => t.Id == task.TopicId));
        Assert.All(HelpContent.Topics(surface, isAdmin: true), t => Assert.Contains(t.IconName, IconNames.All));
        Assert.All(HelpContent.Topics(surface, isAdmin: true), t => Assert.NotEmpty(t.HowTos));
    }

    [Theory]
    [MemberData(nameof(Surfaces))]
    public void Members_NeverGetAdminTopics_NotEvenFromSearch(HelpSurface surface)
    {
        Assert.DoesNotContain(HelpContent.Topics(surface, isAdmin: false), t => t.AdminOnly);
        Assert.Contains(HelpContent.Search(surface, true, "provider click"), h => h.Topic.AdminOnly);
        Assert.DoesNotContain(HelpContent.Search(surface, false, "provider click"), h => h.Topic.AdminOnly);
    }

    [Fact]
    public void Search_NeedsEveryWord_AndIgnoresCase()
    {
        Assert.Contains(HelpContent.Search(HelpSurface.Web, false, "PRIVATE conversation"), h => h.Topic.Id == "chat");
        Assert.Empty(HelpContent.Search(HelpSurface.Web, false, "private zzzz"));
        Assert.Empty(HelpContent.Search(HelpSurface.Web, false, "   "));
    }

    [Fact]
    public void EachSurface_NamesItsOwnButtons()
    {
        static string All(HelpSurface s) => string.Join(' ', HelpContent.Topics(s, true).SelectMany(t => t.HowTos).SelectMany(h => h.Steps));
        Assert.Contains("Chat as", All(HelpSurface.Web), StringComparison.Ordinal);
        Assert.DoesNotContain("Launch chat", All(HelpSurface.Web), StringComparison.Ordinal);
        Assert.Contains("Launch chat", All(HelpSurface.Desktop), StringComparison.Ordinal);
        Assert.DoesNotContain("G then H", All(HelpSurface.Desktop), StringComparison.Ordinal);
    }

    [Fact]
    public void MemberTopics_NeverSendAMemberToAnAdminPage()
    {
        var targets = HelpContent.Topics(HelpSurface.Desktop, isAdmin: false).SelectMany(t => t.HowTos)
            .Where(h => h.Target is not null).Select(h => HelpViewModel.PageFor(h.Target!.Value)).ToList();
        Assert.NotEmpty(targets);
        Assert.All(targets, page => Assert.False(MainViewModel.IsAdminOnlyPage(page), page));
    }

    [Fact]
    public void Rails_PutHelpBelowKnowledgeAndArtifacts()
    {
        var expanded = AppNavModel.ExpandedGroupKeys.ToList();
        Assert.Equal(expanded.IndexOf("knowledge") + 1, expanded.IndexOf("artifacts"));
        Assert.Equal(expanded.IndexOf("artifacts") + 1, expanded.IndexOf("help"));
        Assert.Equal("/help", AppNavModel.Groups.Single(g => g.Key == "help").Href);
        Assert.False(AppNavModel.Groups.Single(g => g.Key == "help").AdminOnly);
        Assert.Equal("help", AppNavViewModel.GroupForPage("Help"));
    }

    [AvaloniaFact]
    public void Desktop_Views_SwitchBetweenHomeTopicAndEverything()
    {
        var vm = new HelpViewModel(() => false);
        var asked = new List<string>();
        vm.NavigateRequested += asked.Add;
        var window = new Window { Width = 1100, Height = 900, Content = new HelpView { DataContext = vm } };
        window.Show();
        try
        {
            List<string?> Texts()
            {
                window.CaptureRenderedFrame()?.Dispose();
                return window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            }

            var home = Texts();
            Assert.Contains("How can we help?", home);
            Assert.Contains("Getting started", home);
            Assert.DoesNotContain("Models and workspaces", home);
            Assert.DoesNotContain("Choose a model", home);
            Shot(window, "help-home.png");

            vm.OpenTopicCommand.Execute("start");
            Assert.Contains("Choose a model", Texts());
            Shot(window, "help-topic.png");

            var open = window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.Content as string == "Open Chat");
            open.Command!.Execute(open.CommandParameter);
            Assert.Equal(["Chat"], asked);

            vm.ShowEverythingCommand.Execute(null);
            var all = Texts();
            Assert.Contains("Choose a model", all);
            Assert.Contains("I cannot find a conversation", all);
            Assert.DoesNotContain("Add a model provider", all);
            Shot(window, "help-everything.png");
            vm.JumpCommand.Execute(vm.Topics[^1]);

            vm.SearchText = "private";
            Assert.Contains("Keep a conversation private or share it", Texts());
            Assert.DoesNotContain("Choose a model", Texts());
            vm.SearchText = "zzzz";
            Assert.True(vm.HasNoHits);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Shot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("SOVRANT_UI_SHOT_DIR") is { Length: > 0 } dir)
            window.CaptureRenderedFrame()?.Save(Path.Combine(dir, name), PngBitmapEncoderOptions.Default);
    }
}
