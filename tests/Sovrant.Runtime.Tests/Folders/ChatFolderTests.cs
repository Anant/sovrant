using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Api.Types;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Tools;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Tests.Folders;

/// <summary>Project, personal and per-conversation folders on disk (Phase 161), over a real database and real folders.</summary>
public sealed class ChatFolderTests : IAsyncLifetime
{
    private const string Lead = "lead";
    private const string Member = "member";
    private const string Chat = "chat-1";

    // Folders are kept where links lead, and on macOS the temporary folder is behind one (/var).
    private readonly string _root = Resolved(Directory.CreateTempSubdirectory("sovrant-folders-").FullName);
    private readonly SqliteStorageProvider _provider;
    private readonly SqliteProjectStore _projects;
    private readonly SqliteRememberedApprovalStore _approvals;
    private readonly SqliteSessionStore _sessions;
    private readonly ScriptedPerson _person = new();
    private readonly List<(string Tool, string Input)> _ran = [];
    private string _workspaceId = string.Empty;
    private GovernanceConfig _governance = new();

    public ChatFolderTests()
    {
        _provider = new(NullLogger<SqliteStorageProvider>.Instance, Path.Combine(_root, "test.db"));
        _projects = new(_provider, new SqliteWorkspaceStore(_provider));
        _approvals = new(_provider);
        _sessions = new(_provider);
        Directory.CreateDirectory(In("site"));
        Directory.CreateDirectory(In("other"));
    }

    public async ValueTask InitializeAsync()
    {
        await _provider.InitializeAsync();
        foreach (var user in new[] { Lead, Member })
            Run($"INSERT INTO users (user_id, role, status, created_at, updated_at) VALUES ('{user}', 'user', 'active', '2026-01-01', '2026-01-01')");
        var workspaces = new SqliteWorkspaceStore(_provider);
        _workspaceId = (await workspaces.CreateTeamWorkspaceAsync("Team", "team", Lead)).WorkspaceId;
        await workspaces.AddMemberAsync(_workspaceId, Member, WorkspaceRole.Member);
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task NothingSet_ChangesNothing()
    {
        await StartChatAsync(Lead);

        var result = await CallAsync("Write", In("other/a.txt"));

        Assert.False(result.IsError);
        Assert.Empty(_person.Asked);
    }

    [Theory]
    [InlineData("Write", "site/a.txt", true)]
    [InlineData("Write", "other/a.txt", false)]
    [InlineData("Edit", "site/../other/a.txt", false)]
    [InlineData("Read", "other/a.txt", true)]
    public async Task CiRun_ChangesNoFileOutsideItsFolder(string tool, string file, bool allowed)
    {
        await StartChatAsync(Lead);

        var result = await CallAsync(tool, In(file), limit: In("site"));

        Assert.Equal(allowed, !result.IsError);
        Assert.Equal(allowed ? 1 : 0, _ran.Count);
        Assert.Empty(_person.Asked);
    }

    [Theory]
    [InlineData("echo hi > a.txt", true)]
    [InlineData("echo hi > ../other/a.txt", false)]
    [InlineData("rm -r /var/lib/something", false)]
    public async Task CiRun_RunsNoCommandThatNamesAPathOutsideItsFolder(string command, bool allowed)
    {
        await StartChatAsync(Lead);

        var result = await CallAsync("Bash", command, limit: In("site"));

        Assert.Equal(allowed, !result.IsError);
    }

    // The check mcp-server and the swarm make before they run a tool themselves.
    [Theory]
    [InlineData("site/a.txt", false)]
    [InlineData("other/a.txt", true)]
    public async Task CheckingACall_BlocksWhatTheLimitRefuses(string file, bool blocked)
    {
        await StartChatAsync(Lead);
        var executor = Executor(new InMemoryToolRegistry(), PermissionMode.BypassPermissions, In("site"));
        var input = JsonSerializer.SerializeToElement(new { file_path = In(file) });

        var check = await executor.CheckAsync("Write", input);

        Assert.Equal(blocked, check.Block is not null);
        Assert.False(check.MustAsk);
    }

    [Fact]
    public async Task ProjectMadeBeforeThisFeature_HasNoLimit()
    {
        var project = await StartChatInProjectAsync(Lead);
        Run($"DELETE FROM project_config WHERE project_id = '{project}'");

        Assert.False((await CallAsync("Write", In("other/a.txt"))).IsError);
        Assert.Empty(_person.Asked);
    }

    [Fact]
    public async Task ListedFolder_RunsWithoutAQuestion_AndOthersAsk()
    {
        var project = await StartChatInProjectAsync(Lead);
        Assert.Null(await Service().AddAsync(FolderOwner.Project, project, In("site")));

        Assert.False((await CallAsync("Write", In("site/a.txt"))).IsError);
        Assert.Empty(_person.Asked);

        var refused = await CallAsync("Write", In("other/a.txt"));

        Assert.True(refused.IsError);
        Assert.Contains("directory_access_denied", refused.Output, StringComparison.Ordinal);
        var asked = Assert.Single(_person.Asked);
        Assert.Equal((FolderQuestion.UseFolder, In("other"), true, true), (asked.Question, asked.Folder, asked.Writes, asked.CanKeep));
        Assert.Single(_ran);
    }

    [Theory]
    [InlineData("site/../other/a.txt")]
    [InlineData("site/link/a.txt")]
    public async Task LeavingAListedFolder_Asks(string path)
    {
        var project = await StartChatInProjectAsync(Lead);
        await Service().AddAsync(FolderOwner.Project, project, In("site"));
        Directory.CreateSymbolicLink(In("site/link"), In("other"));

        Assert.True((await CallAsync("Read", In(path))).IsError);

        Assert.Equal(In("other"), Assert.Single(_person.Asked).Folder);
    }

    [Fact]
    public async Task AllowForThisChat_HoldsInThatChatOnly()
    {
        var project = await StartChatInProjectAsync(Lead);
        await Service().AddAsync(FolderOwner.Project, project, In("site"));
        _person.Answers.Enqueue(new(FolderChoice.AllowForChat));

        Assert.False((await CallAsync("Write", In("other/a.txt"))).IsError);
        Assert.False((await CallAsync("Write", In("other/b.txt"))).IsError);
        Assert.Single(_person.Asked);
        Assert.Equal([In("other")], (await Service().GetForChatAsync(Lead, Chat)).AddedForChat);
        Assert.Empty((await Service().GetForChatAsync(Lead, "chat-2")).AddedForChat);
        Assert.Equal([In("site")], (await Service().GetAsync(FolderOwner.Project, project)).Listed);

        await _sessions.DeleteAsync(Chat, Lead);
        Assert.Empty(await _approvals.ListAsync(Lead, Chat));
    }

    [Theory]
    [InlineData(Lead, true)]
    [InlineData(Member, false)]
    public async Task AllowForThisProject_NeedsTheLead(string user, bool kept)
    {
        var project = await StartChatInProjectAsync(user);
        await Service().AddAsync(FolderOwner.Project, project, In("site"));
        _person.Answers.Enqueue(new(FolderChoice.AllowAndKeep));

        Assert.False((await CallAsync("Write", In("other/a.txt"), user)).IsError);

        Assert.Equal(kept, Assert.Single(_person.Asked).CanKeep);
        Assert.Equal(kept, (await Service().GetAsync(FolderOwner.Project, project)).Listed.Contains(In("other")));
    }

    [Fact]
    public async Task ShellCommand_ThatNamesAFolder_Asks()
    {
        var project = await StartChatInProjectAsync(Lead);
        await Service().AddAsync(FolderOwner.Project, project, In("site"));

        Assert.False((await CallAsync("Bash", $"cat {In("site/a.txt")}")).IsError);
        Assert.True((await CallAsync("Bash", $"cat {In("other/a.txt")}")).IsError);

        Assert.Equal($"cat {In("other/a.txt")}", Assert.Single(_person.Asked).Command);
    }

    [Fact]
    public async Task ApprovingTheFolder_IsEnoughForAFile_ButNotForACommand()
    {
        await StartChatAsync(Lead);
        await Service().AddAsync(FolderOwner.Person, Lead, In("site"));
        _person.Answers.Enqueue(new(FolderChoice.AllowForChat));
        await CallAsync("Write", In("other/a.txt"), mode: PermissionMode.Default);
        Assert.Equal(0, _person.Confirmations);

        _person.Answers.Enqueue(new(FolderChoice.AllowForChat));
        Directory.CreateDirectory(In("third"));
        await CallAsync("Bash", $"cat {In("third/a.txt")}", mode: PermissionMode.Default);
        Assert.Equal(1, _person.Confirmations);
    }

    [Fact]
    public async Task NoFolders_FirstNewFile_AsksWhereToSave_AndKeepsTheAnswer()
    {
        var project = await StartChatInProjectAsync(Lead);
        _person.Answers.Enqueue(new(FolderChoice.AllowAndKeep, In("site")));

        var result = await CallAsync("Write", In("other/report.md"));

        Assert.Equal(FolderQuestion.WhereToSave, Assert.Single(_person.Asked).Question);
        // Written with this system's separators, which the tool's JSON input escapes on Windows.
        var saved = Path.Combine(_root, "site", "report.md");
        Assert.Contains(saved, result.Output, StringComparison.Ordinal);
        using var ran = System.Text.Json.JsonDocument.Parse(Assert.Single(_ran).Input);
        Assert.Equal(saved, ran.RootElement.GetProperty("file_path").GetString());
        Assert.Equal(In("site"), (await Service().GetAsync(FolderOwner.Project, project)).SaveHere);
    }

    [Fact]
    public async Task NoFolders_ForThisChatOnly_BecomesItsSaveFolder()
    {
        await StartChatInProjectAsync(Member);
        _person.Answers.Enqueue(new(FolderChoice.AllowForChat, In("site")));

        await CallAsync("Write", In("other/report.md"), Member);

        Assert.Equal(In("site"), (await Service().GetForChatAsync(Member, Chat)).SaveHere);
    }

    [Fact]
    public async Task WhereToSave_RefusesASystemFolder()
    {
        await StartChatInProjectAsync(Lead);
        _person.Answers.Enqueue(new(FolderChoice.AllowForChat, SystemFolder));

        var result = await CallAsync("Write", In("other/report.md"));

        Assert.Contains("system folder", result.Output, StringComparison.Ordinal);
        Assert.Empty(_ran);
    }

    [Fact]
    public async Task SystemFolder_IsNeverOffered()
    {
        var project = await StartChatInProjectAsync(Lead);
        await Service().AddAsync(FolderOwner.Project, project, In("site"));

        Assert.True((await CallAsync("Read", Path.Combine(SystemFolder, "hosts"))).IsError);
        Assert.Empty(_person.Asked);
        Assert.NotNull(await Service().AddAsync(FolderOwner.Project, project, SystemFolder));
    }

    [Fact]
    public async Task AdminLimit_IsNeverWidened()
    {
        var project = await StartChatInProjectAsync(Lead);
        _governance = new GovernanceConfig();
        _governance.AllowedLocations.Add(In("site") + "/**");
        await Service().AddAsync(FolderOwner.Project, project, In("site"));

        Assert.Contains("admin", await Service().AddAsync(FolderOwner.Project, project, In("other")), StringComparison.Ordinal);
        Assert.NotNull(await Service().AddForChatAsync(Lead, Chat, In("other")));
        Assert.True((await CallAsync("Write", In("other/a.txt"))).IsError);
        Assert.Empty(_person.Asked);
    }

    [Fact]
    public async Task Search_DoesNotFollowALinkOut()
    {
        var project = await StartChatInProjectAsync(Lead);
        await Service().AddAsync(FolderOwner.Project, project, In("site"));
        Directory.CreateSymbolicLink(In("site/link"), In("other"));
        var access = new GovernanceFolderAccess(LiveSettings.Static(_governance));
        (bool Inside, bool Out)? seen = null;

        await CallAsync("Glob", In("site"), onRun: () => seen = (access.CanRead(In("site/a.txt")), access.CanRead(In("site/link/a.txt"))));

        Assert.Equal((true, false), seen);
        Assert.True(access.CanRead(In("other/a.txt"))); // Only while the tool runs.
    }

    [Fact]
    public async Task SaveHere_FollowsTheList()
    {
        await Service().AddAsync(FolderOwner.Person, Lead, In("site"));
        await Service().AddAsync(FolderOwner.Person, Lead, In("other") + "/");
        Assert.Equal(In("site"), (await Service().GetAsync(FolderOwner.Person, Lead)).SaveHere);

        Assert.Null(await Service().SetSaveHereAsync(FolderOwner.Person, Lead, In("other")));
        Assert.NotNull(await Service().SetSaveHereAsync(FolderOwner.Person, Lead, In("third")));
        await Service().RemoveAsync(FolderOwner.Person, Lead, In("other"));
        await Service().RemoveAsync(FolderOwner.Person, Lead, In("site"));

        var folders = await Service().GetAsync(FolderOwner.Person, Lead);
        Assert.Empty(folders.Listed);
        Assert.Null(folders.SaveHere);
        Assert.True(folders.AsksFirst); // Emptying the list means "ask", not "anywhere".
    }

    [Fact]
    public async Task Approvals_Expire_AndCanBeRevokedByTheirOwnerOnly()
    {
        var clock = new Clock();
        var store = new SqliteRememberedApprovalStore(_provider, clock);
        await store.AddAsync(Lead, null, RememberedApprovalKind.Command, "npm test", TimeSpan.FromHours(1));
        await store.AddAsync(Lead, Chat, RememberedApprovalKind.Folder, In("site"));

        var command = Assert.Single(await store.ListAsync(Lead, "chat-2"));
        Assert.False(await store.RevokeAsync(Member, command.Id));
        clock.Now += TimeSpan.FromMinutes(61);
        Assert.Equal(RememberedApprovalKind.Folder, Assert.Single(await store.ListAsync(Lead)).Kind);
        await Assert.ThrowsAsync<ArgumentException>(() => store.AddAsync(Lead, null, RememberedApprovalKind.Command, "x"));
    }

    [Fact]
    public void Note_NamesTheFolders()
    {
        Assert.Empty(FolderNote.For(new(FolderOwner.Person, null, [], [], null, AsksFirst: false)));
        Assert.Contains("create it in /a", FolderNote.For(new(FolderOwner.Person, null, ["/a"], [], "/a", AsksFirst: true)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutASignedInUser_TheOwnersFoldersCount()
    {
        await StartChatAsync(Lead);
        await Service().AddAsync(FolderOwner.Person, Lead, In("site"));
        _person.Answers.Enqueue(new(FolderChoice.AllowForChat));

        Assert.False((await CallAsync("Read", In("other/a.txt"), user: null)).IsError);

        Assert.Equal([In("other")], (await Service().GetForChatAsync(Lead, Chat)).AddedForChat);
    }

    private static string SystemFolder => OperatingSystem.IsWindows() ? @"C:\Windows" : "/etc";

    // FollowLinks answers with forward slashes on Windows, so the separators are put back.
    private static string Resolved(string path) => Path.GetFullPath(FolderPath.FollowLinks(path) ?? path);

    private string In(string relative) => Path.Combine(_root, relative);

    // ── A shared server (Phase 167) ───────────────────────────────────────

    private FolderService? _server;

    /// <summary>The service as Web and Server have it: one for all chats, and only an admin's folders.</summary>
    private void OnAServer(Action<CodeFolderUse>? grant = null)
    {
        _governance = new() { CodeFolderUse = new() };
        _governance.AllowedLocations.Add(In("site"));
        grant?.Invoke(_governance.CodeFolderUse);
        _server = new(_projects, new Sovrant.Runtime.Preferences.SqliteUserPreferenceStore(_provider), _approvals, _sessions,
            LiveSettings.Static(_governance), new NoHostRule());
    }

    [Fact]
    public async Task OnAServer_NobodyButGovernanceSetsAFolder()
    {
        var project = await StartChatInProjectAsync(Lead);
        await Service().AddAsync(FolderOwner.Project, project, In("site"));
        await _approvals.AddAsync(Lead, Chat, RememberedApprovalKind.Folder, In("other"));
        OnAServer();

        Assert.NotNull(await Service().AddAsync(FolderOwner.Project, project, In("site")));
        Assert.NotNull(await Service().AddForChatAsync(Lead, Chat, In("site")));
        Assert.False(await Service().CanEditAsync(FolderOwner.Project, project, Lead));
        // What was set before no longer counts.
        Assert.Empty((await Service().GetForChatAsync(Lead, Chat)).All);
        Assert.Equal([In("site")], await Service().GetOwnListAsync(FolderOwner.Project, project));

        var refused = await CallAsync("Write", In("site/a.txt"));

        Assert.True(refused.IsError);
        Assert.Contains("Only an admin", refused.Output, StringComparison.Ordinal);
        Assert.Empty(_person.Asked);
        Assert.Empty(_ran);
    }

    [Fact]
    public async Task OnAServer_TheAdminsFolderWorks_AndOutsideItIsRefused()
    {
        var project = await StartChatInProjectAsync(Lead);
        OnAServer(use => use.Projects[project] = new([In("site"), In("other")], In("site")));

        // "other" is not inside a code folder, so giving it does nothing.
        Assert.Equal([In("site")], (await Service().GetForChatAsync(Lead, Chat)).All);
        Assert.False((await CallAsync("Write", In("site/a.txt"))).IsError);
        Assert.True((await CallAsync("Read", In("other/a.txt"))).IsError);
        Assert.Empty(_person.Asked);
    }

    [Fact]
    public async Task OnAServer_OneReplyAtATimeChangesAFolder()
    {
        await StartChatAsync(Lead);
        OnAServer(use => use.Everyone = new([In("site")]));
        using var mine = Service().BeginReply(Chat);
        var theirs = Service().BeginReply("chat-2");
        Assert.True(Service().TryHold("chat-2", In("site")));

        var busy = await CallAsync("Write", In("site/a.txt"));
        Assert.True(busy.IsError);
        Assert.Contains("Folder in use:", busy.Output, StringComparison.Ordinal);
        Assert.False((await CallAsync("Read", In("site/a.txt"))).IsError);

        theirs!.Dispose();
        Assert.False((await CallAsync("Write", In("site/a.txt"))).IsError);
        Assert.False(Service().TryHold("chat-2", In("site")));
    }

    [Fact]
    public void APersonsGrant_AddsToEveryones_AndAProjectDoesNotInheritEither()
    {
        var use = new CodeFolderUse { Everyone = new(["/a"], "/a") };
        use.People["u"] = new(["/b"], "/b");

        Assert.Equal(["/b", "/a"], use.For(null, "u").Folders);
        Assert.Equal("/b", use.For(null, "u").NewFiles);
        Assert.Equal("/a", use.For(null, "other").NewFiles);
        Assert.Empty(use.For("project", "u").Folders);
    }

    private FolderService Service() => _server
        ?? new(_projects, new Sovrant.Runtime.Preferences.SqliteUserPreferenceStore(_provider), _approvals, _sessions, LiveSettings.Static(_governance));

    private sealed class NoHostRule : IHostToolPolicy
    {
        public string? GetBlockReason(string toolName) => null;
    }

    private Task StartChatAsync(string user) =>
        _sessions.AppendAsync(Chat, new SessionEntry("e1", DateTimeOffset.UtcNow, "user", "hi"), user);

    private async Task<string> StartChatInProjectAsync(string user)
    {
        await StartChatAsync(user);
        var project = await _projects.CreateAsync(_workspaceId, "Site", "site", creatorUserId: Lead);
        Run($"UPDATE sessions SET project_id = '{project.ProjectId}' WHERE session_id = '{Chat}'");
        return project.ProjectId;
    }

    private async Task<ToolExecutionResult> CallAsync(
        string tool, string target, string? user = Lead, PermissionMode mode = PermissionMode.BypassPermissions, Action? onRun = null,
        string? limit = null)
    {
        var registry = new InMemoryToolRegistry();
        registry.Register(new ToolDefinition(tool, JsonDocument.Parse("{}").RootElement), (input, _) =>
        {
            _ran.Add((tool, input.GetRawText()));
            onRun?.Invoke();
            return Task.FromResult("done");
        });
        var executor = Executor(registry, mode, limit);
        var property = tool switch { "Bash" => "command", "Glob" => "path", _ => "file_path" };
        var arguments = JsonSerializer.SerializeToElement(new Dictionary<string, string> { [property] = target });

        using var session = SessionContext.Push(new SessionConfig { SessionId = Chat, OwnerUserId = user });
        return await executor.ExecuteAsync(tool, arguments);
    }

    private DefaultToolExecutor Executor(InMemoryToolRegistry registry, PermissionMode mode, string? limit)
    {
        var monitor = new GovernanceMonitor(
            LiveSettings.Static(_governance), Governance.NullAuditStore.Instance, NullLogger<GovernanceMonitor>.Instance);
        var gate = new FolderGate(Service(), _projects, _person, limit is null ? null : new CommandLineWriteLimit(limit));
        return new DefaultToolExecutor(registry, new ModeAwarePermissionPolicy(mode), monitor, _person,
            NullLogger<DefaultToolExecutor>.Instance, null, null, null, null, null, gate);
    }

    private void Run(string sql)
    {
        using var connection = ((ISqliteConnectionFactory)_provider).CreateConnection();
        using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Fixed text from this test.
        command.CommandText = sql;
#pragma warning restore CA2100
        command.ExecuteNonQuery();
    }

    private sealed class ScriptedPerson : IToolConfirmationHandler
    {
        public Queue<FolderAnswer> Answers { get; } = [];
        public List<FolderRequest> Asked { get; } = [];
        public int Confirmations { get; private set; }

        public Task<ConfirmationDecision> RequestConfirmationAsync(string toolName, JsonElement input, CancellationToken ct)
        {
            Confirmations++;
            return Task.FromResult(ConfirmationDecision.AllowOnce);
        }

        public Task<FolderAnswer> RequestFolderAsync(FolderRequest request, CancellationToken ct)
        {
            Asked.Add(request);
            return Task.FromResult(Answers.TryDequeue(out var answer) ? answer : FolderAnswer.Declined);
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
