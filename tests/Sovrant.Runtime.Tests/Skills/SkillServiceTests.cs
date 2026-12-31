using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Skills;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Tests.Skills;

/// <summary>Phase 169 - team skills over a real database: who can add and see them, and when scripts run.</summary>
public sealed class SkillServiceTests : IAsyncLifetime
{
    private const string Admin = "admin";
    private const string Member = "member";

    private readonly string _root = Directory.CreateTempSubdirectory("sovrant-skills-").FullName;
    private readonly SqliteStorageProvider _provider;
    private readonly FakeGit _git = new();
    private readonly LibraryService _library;
    private readonly SkillService _skills;
    private string _workspaceId = string.Empty;

    public SkillServiceTests()
    {
        _provider = new(NullLogger<SqliteStorageProvider>.Instance, Path.Combine(_root, "test.db"));
        var workspaces = new SqliteWorkspaceStore(_provider);
        _library = new(new SqliteLibraryStore(_provider), workspaces, new SqliteProjectStore(_provider, workspaces),
            new SqliteSessionStore(_provider), [new PlainTextExtractor()]);
        _skills = new(new SqliteSkillStore(_provider), _git, new PassingScanner(), null);
    }

    public async ValueTask InitializeAsync()
    {
        await _provider.InitializeAsync();
        foreach (var user in new[] { Admin, Member })
            Run($"INSERT INTO users (user_id, role, status, created_at, updated_at) VALUES ('{user}', 'user', 'active', '2026-01-01', '2026-01-01')");
        var workspaces = new SqliteWorkspaceStore(_provider);
        _workspaceId = (await workspaces.CreateTeamWorkspaceAsync("Team", "team", Admin)).WorkspaceId;
        await workspaces.AddMemberAsync(_workspaceId, Member, WorkspaceRole.Member);
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    private void Run(string sql)
    {
        using var conn = _provider.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private async Task<LibraryViewer> As(string user) =>
        await _library.ViewerAsync(user, _workspaceId) ?? throw new InvalidOperationException($"{user} isn't a member");

    private LibraryChat Chat(string user) => new(user, _workspaceId, null, true);

    private static SkillPackage Package(string name, string? script = null)
    {
        List<(string, byte[])> files = [("SKILL.md", Encoding.UTF8.GetBytes($"---\nname: {name}\ndescription: Does {name}.\n---\nSteps for {name}."))];
        if (script is not null)
            files.Add(("scripts/run.py", Encoding.UTF8.GetBytes(script)));
        return SkillFileChecks.Check(files);
    }

    private async Task<TeamSkill> Add(string user, LibraryScope scope, SkillPackage package) =>
        await _skills.AddAsync(await As(user), new LibraryAudience(scope, null), package, SkillSourceKind.Upload);

    // Web and Server: the same library, told who the server's admins are.
    private Task<LibraryViewer?> OnSharedHost(string user, string workspaceId)
    {
        var workspaces = new SqliteWorkspaceStore(_provider);
        var shared = new LibraryService(new SqliteLibraryStore(_provider), workspaces, new SqliteProjectStore(_provider, workspaces),
            new SqliteSessionStore(_provider), [new PlainTextExtractor()], (id, _) => Task.FromResult(id == Admin));
        return shared.ViewerAsync(user, workspaceId);
    }

    [Fact]
    public async Task On_a_shared_host_owning_a_workspace_does_not_allow_scripts()
    {
        var personal = WorkspaceIdentity.DefaultPersonalFor(Member);
        var member = (await OnSharedHost(Member, personal))!;
        var skill = await _skills.AddAsync(member, LibraryAudience.JustMe, Package("own", "print(1)"), SkillSourceKind.Upload);

        Assert.False(_skills.CanAllowScripts(member));
        await Assert.ThrowsAsync<SkillException>(() => _skills.SetScriptsAllowedAsync(member, skill.SkillId, true, "me"));

        // The server's admin isn't in that workspace, and still finds it, reads it and allows it.
        var admin = (await OnSharedHost(Admin, _workspaceId))!;
        Assert.Equal(skill.SkillId, Assert.Single(await _skills.ListAsync(admin)).SkillId);
        Assert.False(_skills.CanManage(admin, skill));
        Assert.Contains(await _skills.FilesAsync(admin, skill.SkillId), f => f.IsScript);
        await _skills.SetScriptsAllowedAsync(admin, skill.SkillId, true, "Ada");

        await _skills.ScriptForChatAsync(new LibraryChat(Member, personal, null, true), "own", "scripts/run.py");
    }

    [Fact]
    public async Task On_a_shared_host_a_server_admin_sees_only_skills_with_scripts_from_elsewhere()
    {
        var personal = WorkspaceIdentity.DefaultPersonalFor(Member);
        await _skills.AddAsync((await OnSharedHost(Member, personal))!, LibraryAudience.JustMe, Package("plain"), SkillSourceKind.Upload);

        Assert.Empty(await _skills.ListAsync((await OnSharedHost(Admin, _workspaceId))!));
    }

    [Fact]
    public async Task An_update_to_a_file_a_script_loads_turns_scripts_off()
    {
        static SkillPackage Version(string helper) => SkillFileChecks.Check(
        [
            ("SKILL.md", Encoding.UTF8.GetBytes("---\nname: notes\ndescription: Notes.\n---\nSteps.")),
            ("run.sh", Encoding.UTF8.GetBytes("source ./lib.txt")),
            ("lib.txt", Encoding.UTF8.GetBytes(helper)),
        ]);
        var admin = await As(Admin);
        _git.Find = new GitFind("https://git.example/a/b", string.Empty, "1111111", [new FoundSkill(string.Empty, Version("echo one"), null)]);
        var skill = Assert.Single(await _skills.ImportAsync(admin, new LibraryAudience(LibraryScope.Team, null), _git.Find, [string.Empty]));
        await _skills.SetScriptsAllowedAsync(admin, skill.SkillId, true, "Ada");

        _git.Find = _git.Find with { Commit = "2222222", Skills = [new FoundSkill(string.Empty, Version("echo two"), null)] };
        var updated = await _skills.ApplyUpdateAsync(admin, skill.SkillId, "2222222");

        Assert.False(updated.ScriptsAllowed);
    }

    [Fact]
    public async Task A_member_editing_an_allowed_skill_turns_its_scripts_off()
    {
        var skill = await Add(Member, LibraryScope.Me, Package("notes", "print(1)"));
        await _skills.SetScriptsAllowedAsync(await As(Admin), skill.SkillId, true, "Ada");

        var edited = await _skills.EditAsync(await As(Member), skill.SkillId, new SkillMarkdown("notes", "Does notes.", null, "Other steps."));

        Assert.False(edited.ScriptsAllowed);
    }

    [Fact]
    public async Task A_member_adds_their_own_but_not_for_the_team()
    {
        var mine = await Add(Member, LibraryScope.Me, Package("notes"));

        await Assert.ThrowsAsync<SkillException>(() => Add(Member, LibraryScope.Team, Package("other")));
        Assert.Empty(await _skills.ListAsync(await As(Admin)));
        Assert.Empty(await _skills.ForChatAsync(Chat(Admin)));
        Assert.Equal(mine.SkillId, Assert.Single(await _skills.ForChatAsync(Chat(Member))).SkillId);
    }

    [Fact]
    public async Task Scripts_stay_off_until_an_admin_allows_them()
    {
        var skill = await Add(Member, LibraryScope.Me, Package("notes", "print(1)"));
        Assert.True(skill.Waiting);

        await Assert.ThrowsAsync<SkillException>(async () =>
            await _skills.SetScriptsAllowedAsync(await As(Member), skill.SkillId, true, "me"));
        await Assert.ThrowsAsync<SkillException>(() => _skills.ScriptForChatAsync(Chat(Member), "notes", "scripts/run.py"));
        await Assert.ThrowsAsync<SkillException>(() => _skills.FileForChatAsync(Chat(Member), "notes", "scripts/run.py"));

        // The admin finds it, reads it and allows it, though it is someone else's own.
        var admin = await As(Admin);
        Assert.Single(await _skills.ListAsync(admin));
        Assert.Contains(await _skills.FilesAsync(admin, skill.SkillId), f => f.IsScript);
        await _skills.SetScriptsAllowedAsync(admin, skill.SkillId, true, "Ada");

        var (script, _) = await _skills.ScriptForChatAsync(Chat(Member), "/notes", "scripts/run.py");
        Assert.Equal("print(1)", Encoding.UTF8.GetString(script.Content));
    }

    [Fact]
    public async Task An_admins_own_script_also_has_to_be_allowed()
    {
        var skill = await Add(Admin, LibraryScope.Team, Package("notes", "print(1)"));

        Assert.False(skill.ScriptsAllowed);
    }

    [Fact]
    public async Task A_chat_is_told_the_skills_it_added_or_named()
    {
        var skill = await Add(Admin, LibraryScope.Team, Package("notes"));

        Assert.Empty(await _skills.NoteAsync(Chat(Member), "s1", "hello"));
        Assert.Contains("Steps for notes", await _skills.NoteAsync(Chat(Member), "s1", "/notes please"), StringComparison.Ordinal);

        await _skills.SetSessionSkillsAsync("s1", [skill.SkillId]);
        Assert.Contains("Steps for notes", await _skills.NoteAsync(Chat(Member), "s1", "hello"), StringComparison.Ordinal);

        await _skills.RemoveAsync(await As(Admin), skill.SkillId);
        Assert.Empty(await _skills.NoteAsync(Chat(Member), "s1", "hello"));
    }

    [Fact]
    public async Task An_update_that_changes_a_script_turns_it_off()
    {
        var admin = await As(Admin);
        _git.Find = new GitFind("https://git.example/a/b", string.Empty, "1111111", [new FoundSkill(string.Empty, Package("notes", "print(1)"), null)]);
        var skill = Assert.Single(await _skills.ImportAsync(admin, new LibraryAudience(LibraryScope.Team, null), _git.Find, [string.Empty]));
        await _skills.SetScriptsAllowedAsync(admin, skill.SkillId, true, "Ada");

        _git.Find = _git.Find with { Commit = "2222222", Skills = [new FoundSkill(string.Empty, Package("notes", "print(2)"), null)] };
        var update = await _skills.CheckUpdateAsync(admin, skill.SkillId);

        Assert.NotNull(update);
        Assert.Equal("scripts/run.py", Assert.Single(update.ChangedScripts));
        Assert.True(Assert.Single(await _skills.ListAsync(admin)).ScriptsAllowed); // looking changes nothing
        var updated = await _skills.ApplyUpdateAsync(admin, skill.SkillId, update.ToCommit);
        Assert.False(updated.ScriptsAllowed);
    }

    [Fact]
    public async Task An_admin_can_keep_git_imports_to_admins()
    {
        await _skills.SetGitAdminsOnlyAsync(await As(Admin), true);

        await Assert.ThrowsAsync<SkillException>(async () => await _skills.FindAsync(await As(Member), "https://git.example/a/b"));
    }

    [Fact]
    public async Task Skills_written_before_move_to_every_workspace()
    {
        Run("""
            DELETE FROM schema_version WHERE version = 59;
            DROP TABLE team_skills; DROP TABLE team_skill_files; DROP TABLE session_skills; DROP TABLE skill_settings;
            INSERT INTO knowledge_pages (knowledge_id, kind, slug, name, tier, body, workspace_id, trigger)
            VALUES ('old1', 'skills', 'house-style', 'house-style', 'User', 'our way', 'global', '/style');
            """);

        await using (var again = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, Path.Combine(_root, "test.db")))
            await again.InitializeAsync();

        var skill = Assert.Single(await _skills.ListAsync(await As(Member)));
        Assert.Equal(("house-style", "/style", "our way", LibraryScope.Team), (skill.Name, skill.Command, skill.Instructions, skill.Scope));
    }

    private sealed class FakeGit : IGitSkillSource
    {
        public GitFind Find { get; set; } = new("https://git.example/a/b", string.Empty, "0", []);

        public Task<GitFind> FindAsync(string address, CancellationToken ct = default) => Task.FromResult(Find);
    }

    private sealed class PassingScanner : ISkillScanner
    {
        public Task ScanAsync(IReadOnlyList<SkillFile> files, CancellationToken ct = default) => Task.CompletedTask;
    }
}
