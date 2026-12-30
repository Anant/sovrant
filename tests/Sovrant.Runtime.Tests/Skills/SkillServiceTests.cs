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
