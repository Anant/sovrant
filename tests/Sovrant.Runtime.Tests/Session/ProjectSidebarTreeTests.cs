using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Tests.Session;

/// <summary>Phase 149 — the project-based sidebar: the Projects section, the Recent list, and what the service loads.</summary>
public sealed class ProjectSidebarTreeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 15, 0, 0, TimeSpan.Zero);

    private static SidebarProject P(string id, string name, bool isPrivate = false, bool pinned = false) => new(id, name, isPrivate, pinned);

    private static SessionFolder F(string id, string name, string? parent, string? project) =>
        new(id, "me", parent, name, 0, Now, Now, project);

    private static SessionListItem S(string id, string? project, string? folder = null, double hoursAgo = 1, string? title = null, bool isPrivate = false) =>
        new(id, title ?? id, Now.AddHours(-hoursAgo), "me", ProjectId: project, FolderId: folder, IsPrivate: isPrivate);

    private static IReadOnlySet<string> Expanded(params string[] ids) => new HashSet<string>(ids, StringComparer.Ordinal);

    // ── Projects section ──────────────────────────────────────────────────

    [Fact]
    public void ProjectRows_PinnedFirst_ThenByName()
    {
        var rows = ProjectSidebarTree.ProjectRows(
            [P("c", "Zeta"), P("a", "Alpha"), P("b", "Beta", pinned: true)], [], [], Expanded());

        Assert.Equal(["b", "a", "c"], rows.Select(r => r.Id));
        Assert.All(rows, r => Assert.Equal(SessionTreeRowKind.Project, r.Kind));
        Assert.True(rows[0].IsPinned);
        Assert.False(rows[1].IsPinned);
    }

    [Fact]
    public void ProjectRows_CollapsedProject_ShowsOnlyItsRow_WithItsConversationCount()
    {
        var rows = ProjectSidebarTree.ProjectRows([P("p1", "Q3 launch")], [F("f1", "Proposals", null, "p1")],
            [S("s1", "p1"), S("s2", "p1", "f1"), S("other", "p2")], Expanded());

        var row = Assert.Single(rows);
        Assert.Equal(2, row.Count);
        Assert.True(row.HasChildren);
        Assert.False(row.IsExpanded);
    }

    [Fact]
    public void ProjectRows_ExpandedProject_ListsFoldersCollapsed_ThenItsLooseConversations()
    {
        var rows = ProjectSidebarTree.ProjectRows(
            [P("p1", "Q3 launch")],
            [F("f1", "Proposals", null, "p1"), F("f2", "Research", null, "p1")],
            [S("kick", "p1", hoursAgo: 5), S("weekly", "p1", hoursAgo: 2), S("draft", "p1", "f1")],
            Expanded("p1"));

        Assert.Equal(["p1", "f1", "f2", "weekly", "kick"], rows.Select(r => r.Id));
        Assert.Equal([0, 1, 1, 1, 1], rows.Select(r => r.Depth));
        Assert.DoesNotContain(rows, r => r.Id == "draft"); // inside the collapsed Proposals folder
        Assert.All(rows, r => Assert.Equal("p1", r.ProjectId));
        Assert.Equal(1, rows.Single(r => r.Id == "f1").Count);
    }

    [Fact]
    public void ProjectRows_ExpandedFolder_ShowsItsConversationsOneLevelDeeper()
    {
        var rows = ProjectSidebarTree.ProjectRows(
            [P("p1", "Q3 launch")],
            [F("f1", "Proposals", null, "p1"), F("f1a", "Drafts", "f1", "p1")],
            [S("v2", "p1", "f1"), S("headline", "p1", "f1a")],
            Expanded("p1", "f1", "f1a"));

        Assert.Equal(["p1", "f1", "f1a", "headline", "v2"], rows.Select(r => r.Id));
        Assert.Equal([0, 1, 2, 3, 2], rows.Select(r => r.Depth));
    }

    [Fact]
    public void ProjectRows_FoldersOfAnotherProjectAndNoProjectFolders_NeverAppearUnderAProject()
    {
        var rows = ProjectSidebarTree.ProjectRows(
            [P("p1", "Q3 launch")],
            [F("fA", "Mine", null, "p1"), F("fB", "Other project's", null, "p2"), F("fC", "No project folder", null, null)],
            [], Expanded("p1"));

        Assert.Equal(["p1", "fA"], rows.Select(r => r.Id));
    }

    [Fact]
    public void ProjectRows_PrivateProject_IsMarked()
    {
        var row = Assert.Single(ProjectSidebarTree.ProjectRows([P("p1", "Billing", isPrivate: true)], [], [], Expanded()));

        Assert.True(row.IsPrivateProject);
    }

    [Fact]
    public void ProjectRows_CapsLooseConversationsPerProject()
    {
        var many = Enumerable.Range(0, ProjectSidebarTree.ProjectLevelLimit + 10).Select(i => S($"s{i}", "p1", hoursAgo: i + 1)).ToList();

        var rows = ProjectSidebarTree.ProjectRows([P("p1", "Q3 launch")], [], many, Expanded("p1"));

        Assert.Equal(1 + ProjectSidebarTree.ProjectLevelLimit, rows.Count);
    }

    // ── Recent ────────────────────────────────────────────────────────────

    [Fact]
    public void RecentGroups_ForAProjectOrNoProjectScope_ShowOnlyNoProjectConversations()
    {
        var sessions = new[] { S("loose", null), S("inproj", "p1"), S("orphan", "deleted-project") };
        var projects = new[] { P("p1", "Q3 launch") };

        foreach (var scope in new[] { SidebarScope.None, SidebarScope.Of("p1") })
        {
            var rows = ProjectSidebarTree.RecentGroups(sessions, projects, scope, Now).SelectMany(g => g.Rows).Select(r => r.Id);
            // A conversation whose project isn't visible is shown as "No project" instead of vanishing.
            Assert.Equal(["loose", "orphan"], rows.Order());
        }
    }

    [Fact]
    public void RecentGroups_AllScope_ShowsEverything_TaggedWithTheProject()
    {
        var sessions = new[] { S("loose", null), S("inproj", "p1") };

        var rows = ProjectSidebarTree.RecentGroups(sessions, [P("p1", "Q3 launch")], SidebarScope.All, Now).SelectMany(g => g.Rows).ToList();

        Assert.Equal(2, rows.Count);
        Assert.Equal("Q3 launch", rows.Single(r => r.Id == "inproj").Meta);
        Assert.Null(rows.Single(r => r.Id == "loose").Meta);
    }

    [Fact]
    public void RecentGroups_GroupsByDay_NewestFirst()
    {
        var sessions = new[]
        {
            S("today", null, hoursAgo: 2),
            S("yesterday", null, hoursAgo: 20),
            S("lastweek", null, hoursAgo: 24 * 4),
            S("older", null, hoursAgo: 24 * 30),
        };

        var groups = ProjectSidebarTree.RecentGroups(sessions, [], SidebarScope.None, Now);

        Assert.Equal(["Today", "Yesterday", "Previous 7 days", "Older"], groups.Select(g => g.Title));
        Assert.Equal(["today", "yesterday", "lastweek", "older"], groups.SelectMany(g => g.Rows).Select(r => r.Id));
    }

    [Fact]
    public void RecentGroups_OmitsEmptyGroups_AndCapsTheTotal()
    {
        var many = Enumerable.Range(0, ProjectSidebarTree.RecentLimit + 15).Select(i => S($"s{i}", null, hoursAgo: i * 0.01 + 0.1)).ToList();

        var groups = ProjectSidebarTree.RecentGroups(many, [], SidebarScope.None, Now);

        Assert.Equal(["Today"], groups.Select(g => g.Title));
        Assert.Equal(ProjectSidebarTree.RecentLimit, groups.Single().Rows.Count);
        Assert.Empty(ProjectSidebarTree.RecentGroups([], [], SidebarScope.All, Now));
    }

    [Fact]
    public void RecentGroups_UsesTheCallersLocalDay()
    {
        // 23:30 UTC the day before is already "Today" for someone at UTC+2 at 01:00.
        var local = new DateTimeOffset(2026, 12, 12, 1, 0, 0, TimeSpan.FromHours(2));
        var s = new SessionListItem("late", "late", new DateTimeOffset(2026, 12, 11, 23, 30, 0, TimeSpan.Zero), "me");

        var groups = ProjectSidebarTree.RecentGroups([s], [], SidebarScope.None, local);

        Assert.Equal("Today", Assert.Single(groups).Title);
    }

    [Fact]
    public void Scope_ForAConversation_IsItsProject_OrNoProject()
    {
        Assert.Equal(SidebarScope.Of("p1"), SidebarScope.For("p1"));
        Assert.Equal(SidebarScope.None, SidebarScope.For(null));
    }

    [Fact]
    public void ScopeLabel_NamesTheScope()
    {
        var projects = new[] { P("p1", "Q3 launch") };

        Assert.Equal("All conversations", ProjectSidebarTree.ScopeLabel(SidebarScope.All, projects));
        Assert.Equal("No project", ProjectSidebarTree.ScopeLabel(SidebarScope.None, projects));
        Assert.Equal("Q3 launch", ProjectSidebarTree.ScopeLabel(SidebarScope.Of("p1"), projects));
        Assert.Equal("No project", ProjectSidebarTree.ScopeLabel(SidebarScope.Of("gone"), projects));
        Assert.Equal("Recent · all conversations", ProjectSidebarTree.RecentTitle(SidebarScope.All));
        Assert.Equal("No project", ProjectSidebarTree.RecentTitle(SidebarScope.Of("p1")));
    }

    // ── The service: projects the person can open, and pins ───────────────

    [Fact]
    public async Task Service_LoadsOnlyProjectsThePersonCanOpen_WithTheirPins_AndTheSessionsProject()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"sovrant_sidebar149_{Guid.NewGuid():N}.db");
        await using var provider = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, dbPath);
        await provider.InitializeAsync();
        try
        {
            var factory = (ISqliteConnectionFactory)provider;
            var workspaces = new SqliteWorkspaceStore(factory);
            var projects = new SqliteProjectStore(factory, workspaces);
            var folders = new SqliteSessionFolderStore(factory);
            var sessions = new SqliteSessionStore(factory);
            var prefs = new SqliteUserPreferenceStore(factory);
            const string Alex = "alex.morgan@example.com", Sam = "sam@example.com";
            foreach (var u in new[] { Alex, Sam })
                Exec(factory, $"INSERT OR IGNORE INTO users (user_id, role, status, created_at, updated_at) VALUES ('{u}','user','active',strftime('%Y-%m-%dT%H:%M:%fZ','now'),strftime('%Y-%m-%dT%H:%M:%fZ','now'))");
            var ws = await workspaces.CreateTeamWorkspaceAsync("Engineering", $"eng-{Guid.NewGuid():N}", Alex);
            await workspaces.AddMemberAsync(ws.WorkspaceId, Sam, WorkspaceRole.Member);
            var open = await projects.CreateAsync(ws.WorkspaceId, "Open", "open", null, Alex);
            var secret = await projects.CreateAsync(ws.WorkspaceId, "Secret", "secret", null, Alex, ProjectVisibility.Private);
            await sessions.AppendAsync("c1", new SessionEntry(Guid.NewGuid().ToString(), DateTimeOffset.UtcNow, "user", "hi"), Sam);
            await folders.MoveConversationAsync(Sam, "c1", open.ProjectId, null);

            var service = new SessionSidebarService(sessions, folders, new PassThroughLinks(), prefs, projects);
            await service.SetPinnedAsync(Sam, open.ProjectId, true);

            var forSam = await service.LoadAsync(Sam, ws.WorkspaceId);
            var forAlex = await service.LoadAsync(Alex, ws.WorkspaceId);

            Assert.Equal([open.ProjectId], forSam.VisibleProjects.Select(p => p.ProjectId));
            Assert.True(forSam.VisibleProjects.Single().IsPinned);
            Assert.Equal(open.ProjectId, forSam.Sessions.Single().ProjectId);
            Assert.Equal(new[] { open.ProjectId, secret.ProjectId }.Order(), forAlex.VisibleProjects.Select(p => p.ProjectId).Order());
            Assert.False(forAlex.VisibleProjects.First(p => p.ProjectId == open.ProjectId).IsPinned); // pins are per person
            Assert.Empty((await service.LoadAsync(Sam)).VisibleProjects); // no workspace given: no projects

            await service.SetPinnedAsync(Sam, open.ProjectId, false);
            Assert.Empty(await service.LoadPinnedAsync(Sam));
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
                try { File.Delete(dbPath + suffix); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* still held */ }
        }
    }

    private static void Exec(ISqliteConnectionFactory factory, string sql)
    {
        using var connection = factory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private sealed class PassThroughLinks : ISessionLinkResolver
    {
        public Task<IReadOnlyList<SessionListItem>> WithLabelsAsync(IReadOnlyList<SessionListItem> items, CancellationToken ct = default) =>
            Task.FromResult(items);
    }
}
