using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Sovrant.Desktop.ViewModels;
using Sovrant.Desktop.Views;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>
/// Phase 149 slice 5 — the Desktop sidebar shows the same project tree as Web: "All conversations", the person's
/// projects (private ones marked) with their conversations, and Recent in date groups. Clicking a row makes its
/// project current; there is no project switcher. Rendered headlessly with the real view and view model.
/// </summary>
public sealed class DesktopProjectSidebarTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Now;

    private static SessionListItem Chat(string id, string title, string? project, DateTimeOffset at, string? folder = null) =>
        new(id, title, at, OwnerUserId: "alex.morgan@example.com", ProjectId: project, FolderId: folder, Labels: []);

    private static SidebarViewModel Build(IReadOnlyList<SessionListItem> sessions, IReadOnlyList<Project> projects, out ActiveContextViewModel context)
    {
        var sessionStore = Empty<ISessionStore>.With(nameof(ISessionStore.ListWithTitlesAsync), Task.FromResult(sessions));
        var projectService = Empty<IProjectService>.With(nameof(IProjectService.ListVisibleAsync), Task.FromResult(projects));
        context = new ActiveContextViewModel(Empty<IWorkspaceService>.Create(), projectService, Empty<IPrincipalAccessor>.Create());
        var sidebar = new SidebarViewModel(sessionStore, new SovrantConfig(), context, Empty<IUserPreferenceStore>.Create(),
            Empty<IProviderProfileStore>.Create(), Empty<ICredentialStore>.Create());
        context.ActiveWorkspaceId = "ws1";
        sidebar.UseFolderService(new SessionSidebarService(sessionStore, Empty<ISessionFolderStore>.Create(),
            Empty<ISessionLinkResolver>.Create(), Empty<IUserPreferenceStore>.Create(), projectService));
        return sidebar;
    }

    private static Project P(string id, string name, ProjectVisibility visibility = ProjectVisibility.Team) => new()
    {
        ProjectId = id, WorkspaceId = "ws1", Name = name, Slug = name.ToLowerInvariant().Replace(' ', '-'), Visibility = visibility,
    };

    private static async Task SettleAsync(SidebarViewModel vm)
    {
        await vm.RefreshSessionsCommand.ExecuteAsync(null);
        for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
    }

    [AvaloniaFact]
    public async Task Sidebar_Renders_AllConversations_Projects_And_Recent_Groups()
    {
        var sessions = new[]
        {
            Chat("s1", "Pricing review", "p1", Now),
            Chat("s2", "Loose thought", null, Now.AddDays(-1)),
            Chat("s3", "Old plan", "p2", Now.AddDays(-30)),
        };
        var sidebar = Build(sessions, [P("p1", "Website relaunch"), P("p2", "Board prep", ProjectVisibility.Private)], out _);
        await SettleAsync(sidebar);

        var window = new Window { Width = 320, Height = 700, Content = new SidebarView { DataContext = sidebar } };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame()?.Dispose();
            var texts = window.GetLogicalDescendants().OfType<TextBlock>()
                .Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).Select(t => t.Text!).ToList();

            Assert.Contains("All conversations", texts);
            Assert.Contains("PROJECTS", texts);
            Assert.Contains("Website relaunch", texts);
            Assert.Contains("Board prep", texts);
            Assert.Contains("Recent · all conversations", texts);
            Assert.Contains("Today", texts);
            Assert.Contains("Yesterday", texts);
            Assert.Contains("Older", texts);
            // In "all conversations" a recent row is tagged with its project.
            Assert.Contains("Website relaunch", sidebar.RecentGroups.SelectMany(g => g.Rows).First(r => r.Id == "s1").Meta);
            Assert.True(sidebar.FolderRows.Single(r => r.Id == "p2").IsPrivateProject);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Dropping_On_A_Conversation_Inside_A_Project_Targets_The_Project_It_Is_In()
    {
        var sessions = new[]
        {
            Chat("s1", "Pricing review", "p1", Now),
            Chat("s2", "Loose thought", null, Now),
        };
        var sidebar = Build(sessions, [P("p1", "Website relaunch")], out _);
        await SettleAsync(sidebar);
        await sidebar.OpenRowCommand.ExecuteAsync(sidebar.FolderRows.Single(r => r.Id == "p1"));
        for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }

        var project = sidebar.FolderRows.Single(r => r.Id == "p1");
        var inside = sidebar.FolderRows.Single(r => r.Id == "s1");

        // A conversation in the project tree stands for the project (or folder) that holds it ...
        Assert.True(inside.AcceptsDrop);
        Assert.Same(project, sidebar.ResolveDropTarget(inside));
        // ... a project is its own target ...
        Assert.Same(project, sidebar.ResolveDropTarget(project));
        // ... and a row in the Recent list is not a place to drop.
        var recent = sidebar.RecentGroups.SelectMany(g => g.Rows).Single(r => r.Id == "s2");
        Assert.False(recent.AcceptsDrop);
        Assert.Null(sidebar.ResolveDropTarget(recent));
    }

    [AvaloniaFact]
    public async Task Clicking_A_Project_Selects_It_And_Recent_Shows_No_Project()
    {
        var sessions = new[]
        {
            Chat("s1", "Pricing review", "p1", Now),
            Chat("s2", "Loose thought", null, Now),
        };
        var sidebar = Build(sessions, [P("p1", "Website relaunch")], out var context);
        await SettleAsync(sidebar);

        var project = sidebar.FolderRows.Single(r => r.Id == "p1");
        Assert.True(project.IsProject);
        await sidebar.OpenRowCommand.ExecuteAsync(project);
        for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }

        Assert.Equal(SidebarScopeKind.Project, context.Scope.Kind);
        Assert.Equal("p1", context.Scope.ProjectId);
        Assert.Equal("p1", sidebar.NewChatProjectId);
        Assert.Equal("No project", sidebar.RecentHeader);
        // The selected project is open: its conversation is a child row; Recent lists only the no-project one.
        Assert.Contains(sidebar.FolderRows, r => r.Id == "s1" && r.IsSession);
        Assert.Equal(["s2"], sidebar.RecentGroups.SelectMany(g => g.Rows).Select(r => r.Id).ToArray());
        Assert.Equal("New chat in Website relaunch", sidebar.NewChatTooltip);

        sidebar.SelectAllConversationsCommand.Execute(null);
        for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        Assert.True(sidebar.IsAllScope);
        Assert.Null(sidebar.NewChatProjectId);
    }

    [AvaloniaFact]
    public async Task Clicking_An_Open_Project_Closes_It_And_It_Stays_Closed()
    {
        var sidebar = Build([Chat("s1", "Pricing review", "p1", Now)], [P("p1", "Website relaunch")], out _);
        await SettleAsync(sidebar);
        sidebar.CurrentSessionId = "s1";

        async Task ClickProjectAsync()
        {
            await sidebar.OpenRowCommand.ExecuteAsync(sidebar.FolderRows.Single(r => r.Id == "p1"));
            for (var i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        }

        bool IsOpen() => sidebar.FolderRows.Any(r => r.Id == "s1");

        if (!IsOpen()) await ClickProjectAsync();
        Assert.True(IsOpen());

        await ClickProjectAsync();
        Assert.False(IsOpen());
        await SettleAsync(sidebar); // a reload (window focus, a run finishing) leaves it closed
        Assert.False(IsOpen());

        await ClickProjectAsync();
        Assert.True(IsOpen());
    }

    [AvaloniaFact]
    public async Task PaletteTargets_Find_Projects_And_Conversations_And_Offer_Actions()
    {
        var sidebar = Build([Chat("s1", "Pricing review", "p1", Now), Chat("s2", "Loose thought", null, Now)],
            [P("p1", "Website relaunch")], out _);
        await SettleAsync(sidebar);

        var none = sidebar.PaletteTargets(string.Empty);
        Assert.DoesNotContain(none, t => t.Kind is "Project" or "Conversation");
        Assert.Contains(none, t => t.Id == "new-project");
        Assert.Contains(none, t => t.Id == "shortcuts");

        var web = sidebar.PaletteTargets("web");
        Assert.Contains(web, t => t.Kind == "Project" && t.Id == "p1");
        Assert.DoesNotContain(web, t => t.Id == "new-project");

        var pricing = sidebar.PaletteTargets("pricing");
        var hit = Assert.Single(pricing, t => t.Kind == "Conversation");
        Assert.Equal("s1", hit.Id);
        Assert.Equal("Website relaunch", hit.Detail);
    }

    [Theory]
    [InlineData("Q4 planning!", "q4-planning")]
    [InlineData("  Board   prep  ", "board-prep")]
    [InlineData("!!!", "project")]
    public void Slugify_Makes_A_Url_Slug(string name, string slug) => Assert.Equal(slug, SidebarViewModel.Slugify(name));

    [Fact]
    public void DeleteWarning_Says_Conversations_Move_And_Lists_What_Is_Removed()
    {
        var text = ProjectPageViewModel.DescribeImpact(
            new ProjectDeleteImpact { Conversations = 3, ConversationsOfOthers = 1, Folders = 2, Members = 4, MemoryEntries = 1 },
            new Sovrant.Runtime.Projects.ProjectArtifactCounts(5, 2));
        Assert.Contains("3 conversations (1 belong to other people) move to “No project” and are not deleted.", text, StringComparison.Ordinal);
        Assert.Contains("2 folders, 4 members, 1 memory note, 5 artifacts (2 of them documents)", text, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task TopBar_Is_Search_Only_For_One_Workspace_And_Has_No_Model_Or_Project_Picker()
    {
        var sidebar = Build([], [], out var context);
        var window = new Window { Width = 900, Height = 120, Content = new TopContextBarView { DataContext = sidebar } };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame()?.Dispose();
            var texts = window.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).Select(t => t.Text!).ToList();
            Assert.Contains("Search conversations and projects...", texts);
            Assert.DoesNotContain(window.GetLogicalDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == "Switch workspace"); // one workspace: no picker
            Assert.DoesNotContain(window.GetLogicalDescendants().OfType<ComboBox>(), c => c.IsEffectivelyVisible); // and no project picker
            Assert.False(context.HasMultipleWorkspaces);
            context.Workspaces.Add(new WorkspaceOption { Id = "a", Name = "Personal", Type = "Personal" });
            context.Workspaces.Add(new WorkspaceOption { Id = "b", Name = "Acme", Type = "Team" });
            Dispatcher.UIThread.RunJobs();
            Assert.True(context.HasMultipleWorkspaces);
            // Two workspaces: the mock's picker button (workspace name + chevron, popover on click) sits beside the search.
            Assert.Single(window.GetLogicalDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == "Switch workspace");
            Assert.DoesNotContain(window.GetLogicalDescendants().OfType<ComboBox>(), c => c.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public async Task MovePicker_Asks_Before_Widening_And_Passes_The_Choice()
    {
        var dialog = new SessionFolderDialogViewModel();
        (string? Project, string? Folder, bool Confirm, bool Private)? moved = null;
        var rows = new[]
        {
            new FolderPickRowViewModel("p1", null, "Website relaunch", 0, null, false, isProject: true),
            new FolderPickRowViewModel("p1", "f1", "Drafts", 1, null, false),
        };
        dialog.OpenMove("Move “Pricing”", "", "No project", null, null, rows, isFolderMove: false,
            assess: project => Task.FromResult(project == "p1"
                ? new Sovrant.Runtime.Projects.MoveImpact(true, ["sam@example.com"])
                : Sovrant.Runtime.Projects.MoveImpact.None),
            move: (p, f, confirm, priv) => { moved = (p, f, confirm, priv); return Task.CompletedTask; },
            createFolder: (_, _, _) => Task.FromResult<(string, IReadOnlyList<FolderPickRowViewModel>)>(("f2", rows)));

        Assert.False(dialog.CanMove);                       // nothing chosen yet
        Assert.False(dialog.CanCreateFolder);               // a conversation can't have a folder outside a project
        dialog.SelectFolderCommand.Execute(rows[1]);
        for (var i = 0; i < 20 && !dialog.HasImpact; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }

        Assert.True(dialog.CanMove);
        Assert.True(dialog.CanCreateFolder);
        Assert.True(dialog.HasImpact);
        Assert.Contains("1 more person", dialog.ImpactText, StringComparison.Ordinal);
        Assert.True(dialog.MakePrivate);                    // the safe choice is the default

        dialog.ChooseKeepSharedCommand.Execute(null);
        await dialog.ConfirmMoveCommand.ExecuteAsync(null);
        Assert.Equal(("p1", "f1", true, false), moved);     // widening confirmed, kept Shared
        Assert.False(dialog.IsMoveOpen);
    }

    [AvaloniaFact]
    public void Dialogs_And_ProjectPage_Render_Without_Errors()
    {
        // New project dialog + shortcuts sheet
        var dialog = new SessionFolderDialogViewModel();
        dialog.OpenNewProject((_, _) => Task.CompletedTask);
        var overlay = new SessionFolderDialogOverlay { DataContext = dialog };
        var window = new Window { Width = 800, Height = 600, Content = overlay };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Dispose();
        var texts = window.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains("New project", texts);
        dialog.OpenShortcuts();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()?.Dispose();
        Assert.Contains(window.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible), t => t.Text == "Keyboard shortcuts");
        window.Close();

        // Project page shell (nothing loaded: the fakes return no project)
        var page = new ProjectPageViewModel("p1", Empty<IProjectService>.Create(), Empty<IWorkspaceService>.Create(),
            Empty<Sovrant.Runtime.Users.IUserService>.Create(), Empty<ISessionStore>.Create(),
            Empty<Sovrant.Runtime.Artifacts.IArtifactStore>.Create(), Empty<IPrincipalAccessor>.Create());
        var pageWindow = new Window { Width = 1000, Height = 700, Content = new ProjectPageView { DataContext = page } };
        pageWindow.Show();
        Dispatcher.UIThread.RunJobs();
        pageWindow.CaptureRenderedFrame()?.Dispose();
        pageWindow.Close();

        // Projects list
        var list = new ProjectsView { DataContext = new ProjectsViewModel(Empty<IProjectService>.Create(),
            new ActiveContextViewModel(Empty<IWorkspaceService>.Create(), Empty<IProjectService>.Create(), Empty<IPrincipalAccessor>.Create()),
            Empty<IPrincipalAccessor>.Create()) };
        var listWindow = new Window { Width = 900, Height = 600, Content = list };
        listWindow.Show();
        Dispatcher.UIThread.RunJobs();
        listWindow.CaptureRenderedFrame()?.Dispose();
        Assert.Contains(listWindow.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible), t => t.Text == "Projects");
        listWindow.Close();
    }

    [Fact]
    public void AgentSessions_Group_By_Status_And_Skip_Empty_Groups()
    {
        Sovrant.Runtime.Workflows.Workflow W(string goal, Sovrant.Runtime.Workflows.WorkflowStatus status) => new(goal, goal, status, "{}", DateTimeOffset.Now, DateTimeOffset.Now);
        var groups = AgentSessionsViewModel.Group(
        [
            W("Draft the launch plan", Sovrant.Runtime.Workflows.WorkflowStatus.AwaitingHuman),
            W("Audit billing", Sovrant.Runtime.Workflows.WorkflowStatus.Running),
            W("Old report", Sovrant.Runtime.Workflows.WorkflowStatus.Completed),
            W("Second old report", Sovrant.Runtime.Workflows.WorkflowStatus.Failed),
        ]);
        Assert.Equal(["Needs you · 1", "Running · 1", "Done · 2"], groups.Select(g => g.Title).ToArray());
        Assert.Equal("Awaiting you", groups[0].Rows[0].Meta);
        Assert.Empty(AgentSessionsViewModel.Group([]));
    }
}
