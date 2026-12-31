using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Tests.Projects;

/// <summary>
/// Phase 149 on SQLite (V050): Team/Private projects, the Lead rule, project-scoped folders, moving a
/// conversation between projects, and what deleting a project does.
/// </summary>
public sealed class ProjectVisibilityAndFoldersTests : IAsyncDisposable
{
    private const string Alex = "alex.morgan@example.com"; // workspace Owner, Lead of Q3
    private const string Sam = "sam@example.com";          // workspace Member
    private const string Priya = "priya@example.com";      // workspace Member
    private const string Outsider = "outsider@example.com"; // not in the workspace

    private readonly string _dbPath;
    private readonly SqliteStorageProvider _provider;
    private readonly IWorkspaceService _workspaces;
    private readonly IProjectService _projects;
    private readonly ISessionFolderStore _folders;
    private readonly ISessionStore _sessions;
    private readonly IProjectConversationMover _mover;
    private readonly string _wsId;

    public ProjectVisibilityAndFoldersTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"sovrant_p149_{Guid.NewGuid():N}.db");
        _provider = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, _dbPath);
        _provider.InitializeAsync().GetAwaiter().GetResult();

        var factory = (ISqliteConnectionFactory)_provider;
        _workspaces = new SqliteWorkspaceStore(factory);
        _projects = new SqliteProjectStore(factory, _workspaces);
        _folders = new SqliteSessionFolderStore(factory);
        _sessions = new SqliteSessionStore(factory);
        _mover = new ProjectConversationMover(_projects, _folders, _sessions);

        foreach (var u in new[] { Alex, Sam, Priya, Outsider })
            SeedUser(u);
        _wsId = _workspaces.CreateTeamWorkspaceAsync("Engineering", $"eng-{Guid.NewGuid():N}", Alex).GetAwaiter().GetResult().WorkspaceId;
        _workspaces.AddMemberAsync(_wsId, Sam, WorkspaceRole.Member).GetAwaiter().GetResult();
        _workspaces.AddMemberAsync(_wsId, Priya, WorkspaceRole.Member).GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        if (File.Exists(_dbPath))
            try { File.Delete(_dbPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp file still held */ }
    }

    private void SeedUser(string userId)
    {
        using var connection = ((ISqliteConnectionFactory)_provider).CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO users (user_id, role, status, created_at, updated_at)
            VALUES ($id, 'user', 'active', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
            """;
        cmd.Parameters.AddWithValue("$id", userId);
        cmd.ExecuteNonQuery();
    }

    private Task<Project> NewProject(string name, ProjectVisibility v = ProjectVisibility.Team, string creator = Alex) =>
        _projects.CreateAsync(_wsId, name, name.ToLowerInvariant().Replace(' ', '-'), null, creator, v);

    private async Task Conversation(string id, string owner, bool isPrivate)
    {
        await _sessions.AppendAsync(id, new SessionEntry(Guid.NewGuid().ToString(), DateTimeOffset.UtcNow, "user", "hi"), owner);
        await _sessions.UpdatePrivacyAsync(id, owner, isPrivate);
    }

    // ── Create / Lead / visibility ────────────────────────────────────────

    [Fact]
    public async Task Create_AddsTheCreatorAsLead_AndDefaultsToTeam()
    {
        var p = await NewProject("Q3 launch");

        Assert.Equal(ProjectVisibility.Team, p.Visibility);
        var members = await _projects.ListMembersAsync(p.ProjectId);
        var lead = Assert.Single(members);
        Assert.Equal((Alex, ProjectRole.Lead), (lead.UserId, lead.Role));
        Assert.Equal(ProjectVisibility.Team, (await _projects.GetAsync(p.ProjectId))!.Visibility);
    }

    [Fact]
    public async Task Create_Private_RoundTrips()
    {
        var p = await NewProject("Billing", ProjectVisibility.Private);

        Assert.Equal(ProjectVisibility.Private, (await _projects.GetAsync(p.ProjectId))!.Visibility);
    }

    [Fact]
    public async Task Create_WithoutACreator_HasNoLead()
    {
        var p = await _projects.CreateAsync(_wsId, "Legacy", "legacy");

        Assert.Empty(await _projects.ListMembersAsync(p.ProjectId));
    }

    [Fact]
    public async Task HasAccess_Team_IsEveryWorkspaceMember_EvenWithExplicitMembers_ButNotOutsiders()
    {
        var p = await NewProject("Q3 launch");

        Assert.True(await _projects.HasAccessAsync(p.ProjectId, Sam));
        Assert.True(await _projects.HasAccessAsync(p.ProjectId, Priya));
        Assert.False(await _projects.HasAccessAsync(p.ProjectId, Outsider));
    }

    [Fact]
    public async Task HasAccess_Private_MembersAndWorkspaceAdminsOnly()
    {
        var p = await NewProject("Billing", ProjectVisibility.Private, creator: Sam); // Sam is Lead; Alex is the workspace Owner
        await _projects.AddMemberAsync(p.ProjectId, Priya, ProjectRole.Viewer);

        Assert.True(await _projects.HasAccessAsync(p.ProjectId, Sam));
        Assert.True(await _projects.HasAccessAsync(p.ProjectId, Priya));
        Assert.True(await _projects.HasAccessAsync(p.ProjectId, Alex)); // workspace admin
        Assert.False(await _projects.HasAccessAsync(p.ProjectId, Outsider));

        await _projects.RemoveMemberAsync(p.ProjectId, Priya);
        Assert.False(await _projects.HasAccessAsync(p.ProjectId, Priya));
    }

    [Fact]
    public async Task SetVisibility_OnlyTheLeadCan()
    {
        var p = await NewProject("Q3 launch");
        await _projects.AddMemberAsync(p.ProjectId, Sam, ProjectRole.Contributor);

        var notLead = await Assert.ThrowsAsync<ProjectException>(() => _projects.SetVisibilityAsync(p.ProjectId, Sam, ProjectVisibility.Private));
        Assert.Equal(ProjectError.NotLead, notLead.Error);
        // A workspace Owner is not special-cased here: Alex is the Lead, but Priya (a plain member) isn't.
        var stranger = await Assert.ThrowsAsync<ProjectException>(() => _projects.SetVisibilityAsync(p.ProjectId, Priya, ProjectVisibility.Private));
        Assert.Equal(ProjectError.NotLead, stranger.Error);
        Assert.Equal(ProjectVisibility.Team, (await _projects.GetAsync(p.ProjectId))!.Visibility);
    }

    [Fact]
    public async Task SetVisibility_ProjectWithoutALead_NeedsOneAppointedFirst()
    {
        var p = await _projects.CreateAsync(_wsId, "Legacy", "legacy");

        var ex = await Assert.ThrowsAsync<ProjectException>(() => _projects.SetVisibilityAsync(p.ProjectId, Alex, ProjectVisibility.Private));
        Assert.Equal(ProjectError.NoLead, ex.Error);

        Assert.True(await _projects.AppointLeadAsync(p.ProjectId, Alex));
        var switched = await _projects.SetVisibilityAsync(p.ProjectId, Alex, ProjectVisibility.Private);
        Assert.Equal(ProjectVisibility.Private, switched.Visibility);
    }

    [Fact]
    public async Task SetVisibility_ToPrivate_KeepsExactlyTheChosenPeoplePlusLeads_AndAddsNobodyElse()
    {
        var p = await NewProject("Q3 launch");
        await _projects.AddMemberAsync(p.ProjectId, Sam, ProjectRole.Contributor);
        await _projects.AddMemberAsync(p.ProjectId, Priya, ProjectRole.Viewer);

        // Alex keeps Sam; Priya is dropped. Outsider can't be added (not in the workspace).
        var result = await _projects.SetVisibilityAsync(p.ProjectId, Alex, ProjectVisibility.Private, [Sam, Outsider]);

        Assert.Equal(ProjectVisibility.Private, result.Visibility);
        var members = (await _projects.ListMembersAsync(p.ProjectId)).Select(m => m.UserId).Order().ToList();
        Assert.Equal([Alex, Sam], members);
        Assert.False(await _projects.HasAccessAsync(p.ProjectId, Priya));
        Assert.True(await _projects.HasAccessAsync(p.ProjectId, Sam));
    }

    [Fact]
    public async Task SetVisibility_ToPrivate_AddsAKeptWorkspaceMemberWhoWasNotYetOnTheProject()
    {
        var p = await NewProject("Q3 launch");

        await _projects.SetVisibilityAsync(p.ProjectId, Alex, ProjectVisibility.Private, [Priya]);

        var members = await _projects.ListMembersAsync(p.ProjectId);
        Assert.Equal(ProjectRole.Contributor, members.Single(m => m.UserId == Priya).Role);
    }

    [Fact]
    public async Task SetVisibility_BackToTeam_IsAlwaysAllowedForTheLead_AndOpensItUp()
    {
        var p = await NewProject("Billing", ProjectVisibility.Private);
        Assert.False(await _projects.HasAccessAsync(p.ProjectId, Sam));

        await _projects.SetVisibilityAsync(p.ProjectId, Alex, ProjectVisibility.Team);

        Assert.True(await _projects.HasAccessAsync(p.ProjectId, Sam));
        Assert.Single(await _projects.ListMembersAsync(p.ProjectId)); // the member list is left as it was
    }

    [Fact]
    public async Task SetVisibility_NeverChangesAConversationsOwnPrivateFlag()
    {
        var p = await NewProject("Q3 launch");
        await Conversation("shared-1", Alex, isPrivate: false);
        await Conversation("private-1", Alex, isPrivate: true);
        await _folders.MoveConversationAsync(Alex, "shared-1", p.ProjectId, null);
        await _folders.MoveConversationAsync(Alex, "private-1", p.ProjectId, null);

        await _projects.SetVisibilityAsync(p.ProjectId, Alex, ProjectVisibility.Private);

        Assert.False(await _sessions.GetIsPrivateAsync("shared-1"));
        Assert.True(await _sessions.GetIsPrivateAsync("private-1"));
    }

    // ── Project-scoped folders ────────────────────────────────────────────

    [Fact]
    public async Task Folders_SameNameInDifferentProjects_IsAllowed_ButNotTwiceInOne()
    {
        var a = await NewProject("Q3 launch");
        var b = await NewProject("Billing");

        await _folders.CreateInProjectAsync(Alex, "Research", null, a.ProjectId);
        await _folders.CreateInProjectAsync(Alex, "research", null, b.ProjectId);
        await _folders.CreateAsync(Alex, "Research", null); // "No project"

        var dup = await Assert.ThrowsAsync<SessionFolderException>(() => _folders.CreateInProjectAsync(Alex, "RESEARCH", null, a.ProjectId));
        Assert.Equal(SessionFolderError.DuplicateName, dup.Error);
        Assert.Equal(3, (await _folders.ListAsync(Alex)).Count);
    }

    [Fact]
    public async Task Folders_ASubfolderLivesInItsParentsProject()
    {
        var a = await NewProject("Q3 launch");
        var parent = await _folders.CreateInProjectAsync(Alex, "Proposals", null, a.ProjectId);

        var viaLegacyEntryPoint = await _folders.CreateAsync(Alex, "Drafts", parent.FolderId);
        Assert.Equal(a.ProjectId, viaLegacyEntryPoint.ProjectId);

        var other = await NewProject("Billing");
        var wrong = await Assert.ThrowsAsync<SessionFolderException>(() => _folders.CreateInProjectAsync(Alex, "Nope", parent.FolderId, other.ProjectId));
        Assert.Equal(SessionFolderError.WrongProject, wrong.Error);
    }

    [Fact]
    public async Task Folders_CantBeMovedUnderAFolderInAnotherProject()
    {
        var a = await NewProject("Q3 launch");
        var b = await NewProject("Billing");
        var inA = await _folders.CreateInProjectAsync(Alex, "Proposals", null, a.ProjectId);
        var inB = await _folders.CreateInProjectAsync(Alex, "Invoices", null, b.ProjectId);

        var ex = await Assert.ThrowsAsync<SessionFolderException>(() => _folders.MoveAsync(Alex, inA.FolderId, inB.FolderId));
        Assert.Equal(SessionFolderError.WrongProject, ex.Error);
    }

    [Fact]
    public async Task Folders_TheDepthRuleAppliesWithinOneProject()
    {
        var a = await NewProject("Q3 launch");
        string? parent = null;
        for (var i = 1; i <= SessionFolderRules.MaxDepth; i++)
            parent = (await _folders.CreateInProjectAsync(Alex, $"L{i}", parent, a.ProjectId)).FolderId;

        var tooDeep = await Assert.ThrowsAsync<SessionFolderException>(() => _folders.CreateInProjectAsync(Alex, "L6", parent, a.ProjectId));
        Assert.Equal(SessionFolderError.TooDeep, tooDeep.Error);
    }

    [Fact]
    public async Task Folders_Delete_MovesChildrenUpWithinTheSameProject()
    {
        var a = await NewProject("Q3 launch");
        var top = await _folders.CreateInProjectAsync(Alex, "Top", null, a.ProjectId);
        var mid = await _folders.CreateInProjectAsync(Alex, "Mid", top.FolderId, a.ProjectId);
        await _folders.CreateInProjectAsync(Alex, "Leaf", mid.FolderId, a.ProjectId);
        await _folders.CreateInProjectAsync(Alex, "Mid", null, null); // a "No project" folder with the same name must not interfere

        Assert.True(await _folders.DeleteAsync(Alex, mid.FolderId));

        var tree = await _folders.ListAsync(Alex);
        Assert.Equal(top.FolderId, tree.Single(f => f.Name == "Leaf").ParentFolderId);
    }

    // ── Moving a conversation ─────────────────────────────────────────────

    [Fact]
    public async Task MoveConversation_SetsProjectAndFolderTogether_AndLeavesPrivacyAlone()
    {
        var p = await NewProject("Q3 launch");
        var f = await _folders.CreateInProjectAsync(Alex, "Proposals", null, p.ProjectId);
        await Conversation("c1", Alex, isPrivate: false);

        Assert.True(await _folders.MoveConversationAsync(Alex, "c1", p.ProjectId, f.FolderId));

        Assert.Equal(p.ProjectId, await _sessions.GetProjectIdAsync("c1"));
        Assert.Equal(f.FolderId, (await _sessions.ListWithTitlesAsync()).Single(s => s.SessionId == "c1").FolderId);
        Assert.False(await _sessions.GetIsPrivateAsync("c1"));
    }

    [Fact]
    public async Task MoveConversation_FolderFromAnotherProject_IsRefused()
    {
        var a = await NewProject("Q3 launch");
        var b = await NewProject("Billing");
        var inB = await _folders.CreateInProjectAsync(Alex, "Invoices", null, b.ProjectId);
        await Conversation("c1", Alex, isPrivate: true);

        var ex = await Assert.ThrowsAsync<SessionFolderException>(() => _folders.MoveConversationAsync(Alex, "c1", a.ProjectId, inB.FolderId));
        Assert.Equal(SessionFolderError.WrongProject, ex.Error);
        Assert.Null(await _sessions.GetProjectIdAsync("c1"));
    }

    [Fact]
    public async Task MoveConversation_SomeoneElsesConversation_IsASilentNoOp()
    {
        var p = await NewProject("Q3 launch");
        await Conversation("c1", Alex, isPrivate: true);

        Assert.False(await _folders.MoveConversationAsync(Sam, "c1", p.ProjectId, null));
        Assert.Null(await _sessions.GetProjectIdAsync("c1"));
    }

    [Fact]
    public async Task Mover_SharedConversationLeavingAPrivateProject_NeedsConfirmation()
    {
        var billing = await NewProject("Billing", ProjectVisibility.Private);
        var support = await NewProject("Support triage");
        await Conversation("c1", Alex, isPrivate: false);
        await _folders.MoveConversationAsync(Alex, "c1", billing.ProjectId, null);

        var impact = await _mover.AssessAsync(Alex, "c1", support.ProjectId);
        Assert.True(impact.WidensAccess);

        var ex = await Assert.ThrowsAsync<ProjectException>(() => _mover.MoveAsync(Alex, "c1", support.ProjectId, null));
        Assert.Equal(ProjectError.ConfirmationRequired, ex.Error);
        Assert.Equal(billing.ProjectId, await _sessions.GetProjectIdAsync("c1")); // nothing moved

        await _mover.MoveAsync(Alex, "c1", support.ProjectId, null, confirmWidening: true);
        Assert.Equal(support.ProjectId, await _sessions.GetProjectIdAsync("c1"));
        Assert.False(await _sessions.GetIsPrivateAsync("c1")); // the flag was left as it was
    }

    [Fact]
    public async Task Mover_MoveAndMakePrivate_NeedsNoConfirmation_AndSetsTheFlag()
    {
        var billing = await NewProject("Billing", ProjectVisibility.Private);
        var support = await NewProject("Support triage");
        await Conversation("c1", Alex, isPrivate: false);
        await _folders.MoveConversationAsync(Alex, "c1", billing.ProjectId, null);

        await _mover.MoveAsync(Alex, "c1", support.ProjectId, null, makePrivate: true);

        Assert.Equal(support.ProjectId, await _sessions.GetProjectIdAsync("c1"));
        Assert.True(await _sessions.GetIsPrivateAsync("c1"));
    }

    [Fact]
    public async Task Mover_APrivateConversation_MovesFreely_AndStaysPrivate()
    {
        var billing = await NewProject("Billing", ProjectVisibility.Private);
        var support = await NewProject("Support triage");
        await Conversation("c1", Alex, isPrivate: true);
        await _folders.MoveConversationAsync(Alex, "c1", billing.ProjectId, null);

        await _mover.MoveAsync(Alex, "c1", support.ProjectId, null);

        Assert.Equal(support.ProjectId, await _sessions.GetProjectIdAsync("c1"));
        Assert.True(await _sessions.GetIsPrivateAsync("c1"));
    }

    [Fact]
    public async Task Mover_CantMoveIntoAPrivateProjectYouCantOpen()
    {
        var secret = await NewProject("Secret", ProjectVisibility.Private, creator: Alex);
        await Conversation("c1", Sam, isPrivate: true);

        var ex = await Assert.ThrowsAsync<ProjectException>(() => _mover.MoveAsync(Sam, "c1", secret.ProjectId, null));
        Assert.Equal(ProjectError.NoAccess, ex.Error);
        Assert.Null(await _sessions.GetProjectIdAsync("c1"));
    }

    [Fact]
    public async Task Mover_OnlyTheAuthorCanMoveAConversation()
    {
        var p = await NewProject("Q3 launch");
        await Conversation("c1", Alex, isPrivate: false);

        var ex = await Assert.ThrowsAsync<ProjectException>(() => _mover.MoveAsync(Sam, "c1", p.ProjectId, null));
        Assert.Equal(ProjectError.NotFound, ex.Error);
    }

    // ── Deleting a project ────────────────────────────────────────────────

    [Fact]
    public async Task Delete_MovesConversationsToNoProject_AndRemovesItsFoldersAndMembers()
    {
        var p = await NewProject("Q3 launch");
        var other = await NewProject("Billing");
        var top = await _folders.CreateInProjectAsync(Alex, "Proposals", null, p.ProjectId);
        await _folders.CreateInProjectAsync(Alex, "Drafts", top.FolderId, p.ProjectId);
        var keep = await _folders.CreateInProjectAsync(Alex, "Invoices", null, other.ProjectId);
        await Conversation("c1", Alex, isPrivate: false);
        await _folders.MoveConversationAsync(Alex, "c1", p.ProjectId, top.FolderId);

        Assert.True(await _projects.DeleteAsync(p.ProjectId));

        Assert.Null(await _projects.GetAsync(p.ProjectId));
        Assert.Null(await _sessions.GetProjectIdAsync("c1"));
        Assert.Null((await _sessions.ListWithTitlesAsync()).Single(s => s.SessionId == "c1").FolderId);
        Assert.NotNull(await _sessions.GetTitleAsync("c1") ?? ""); // the conversation still exists
        var remaining = await _folders.ListAsync(Alex);
        Assert.Equal([keep.FolderId], remaining.Select(f => f.FolderId).ToList()); // only the other project's folder is left
    }
}
