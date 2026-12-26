using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Tests.Library;

/// <summary>Phase 169 - the Library over a real database: who can add, see and search what.</summary>
public sealed class LibraryTests : IAsyncLifetime
{
    private const string Admin = "admin";
    private const string Member = "member";
    private const string Viewer = "viewer";
    private const string Outsider = "outsider";

    private readonly string _root = Directory.CreateTempSubdirectory("sovrant-library-").FullName;
    private readonly SqliteStorageProvider _provider;
    private readonly SqliteProjectStore _projects;
    private readonly SqliteSessionStore _sessions;
    private readonly LibraryService _library;
    private string _workspaceId = string.Empty;
    private string _projectId = string.Empty;

    public LibraryTests()
    {
        _provider = new(NullLogger<SqliteStorageProvider>.Instance, Path.Combine(_root, "test.db"));
        var workspaces = new SqliteWorkspaceStore(_provider);
        _projects = new(_provider, workspaces);
        _sessions = new(_provider);
        _library = new(new SqliteLibraryStore(_provider), workspaces, _projects, _sessions, [new PlainTextExtractor()]);
    }

    public async ValueTask InitializeAsync()
    {
        await _provider.InitializeAsync();
        foreach (var user in new[] { Admin, Member, Viewer, Outsider })
        {
            using var conn = _provider.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"INSERT INTO users (user_id, role, status, created_at, updated_at) VALUES ('{user}', 'user', 'active', '2026-01-01', '2026-01-01')";
            cmd.ExecuteNonQuery();
        }
        var workspaces = new SqliteWorkspaceStore(_provider);
        _workspaceId = (await workspaces.CreateTeamWorkspaceAsync("Team", "team", Admin)).WorkspaceId;
        await workspaces.AddMemberAsync(_workspaceId, Member, WorkspaceRole.Member);
        await workspaces.AddMemberAsync(_workspaceId, Viewer, WorkspaceRole.Viewer);
        _projectId = (await _projects.CreateAsync(_workspaceId, "Billing", "billing")).ProjectId;
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    private async Task<LibraryViewer> As(string user) =>
        await _library.ViewerAsync(user, _workspaceId) ?? throw new InvalidOperationException($"{user} isn't a member");

    private LibraryChat Chat(string user, bool isPrivate = true, string? project = null) => new(user, _workspaceId, project, isPrivate);

    private Task<LibraryItem> Page(LibraryViewer who, LibraryScope scope, string name, string text, string? project = null) =>
        _library.AddPageAsync(who, new LibraryAudience(scope, project), name, text);

    [Fact]
    public async Task Search_finds_a_passage_by_word_and_stem()
    {
        await Page(await As(Admin), LibraryScope.Team, "Pricing", "Volume discounts apply from 250 seats.");

        var hit = Assert.Single(await _library.SearchAsync(Chat(Member), "what discount for 300 seats?"));

        Assert.Equal("Pricing", hit.Item.Name);
        Assert.Contains("250 seats", hit.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_admins_add_team_items_and_viewers_add_nothing()
    {
        await Assert.ThrowsAsync<LibraryException>(async () => await Page(await As(Member), LibraryScope.Team, "x", "y"));
        await Assert.ThrowsAsync<LibraryException>(async () => await Page(await As(Viewer), LibraryScope.Me, "x", "y"));
        Assert.Null(await _library.ViewerAsync(Outsider, _workspaceId));
        Assert.Null(await _library.ChatAsync(Outsider, null, _workspaceId));
    }

    [Fact]
    public async Task My_items_are_mine_and_stay_out_of_shared_chats()
    {
        await Page(await As(Member), LibraryScope.Me, "Notes", "The launch codename is heron.");

        Assert.Single(await _library.SearchAsync(Chat(Member), "heron"));
        Assert.Empty(await _library.SearchAsync(Chat(Member, isPrivate: false), "heron"));
        Assert.Empty(await _library.SearchAsync(Chat(Admin), "heron"));
        Assert.Empty(await _library.ListAsync(await As(Admin)));
    }

    [Fact]
    public async Task Project_items_are_searched_in_that_project_only_and_need_lead_or_contributor()
    {
        await Assert.ThrowsAsync<LibraryException>(async () => await Page(await As(Member), LibraryScope.Project, "x", "y", _projectId));
        await _projects.AddMemberAsync(_projectId, Member, ProjectRole.Contributor);
        await Page(await As(Member), LibraryScope.Project, "Contract", "Renewal terms are one year.", _projectId);

        Assert.Single(await _library.SearchAsync(Chat(Viewer, project: _projectId), "renewal"));
        Assert.Empty(await _library.SearchAsync(Chat(Member), "renewal"));
    }

    [Fact]
    public async Task A_saved_chat_decides_its_own_project_and_privacy()
    {
        await _sessions.AppendAsync("s1", new SessionEntry("e1", DateTimeOffset.UtcNow, "user", "hello"), Member);
        await _sessions.UpdatePrivacyAsync("s1", Member, isPrivate: false);

        var chat = await _library.ChatAsync(Member, "s1", _workspaceId);

        Assert.NotNull(chat);
        Assert.False(chat.IsPrivate);
    }

    [Fact]
    public async Task Off_items_are_not_searched_and_always_pages_go_with_every_message()
    {
        var admin = await As(Admin);
        var tone = await _library.AddPageAsync(admin, new LibraryAudience(LibraryScope.Team), "Tone", "Sign off with Cheers.", LibraryUse.Always);
        var old = await Page(admin, LibraryScope.Team, "Old rules", "Discounts start at 500.");
        await _library.UpdateAsync(admin, old.ItemId, use: LibraryUse.Off);

        var note = await _library.NoteAsync(Chat(Member));

        Assert.Contains("Sign off with Cheers.", note, StringComparison.Ordinal);
        Assert.DoesNotContain("Old rules", note, StringComparison.Ordinal);
        Assert.Empty(await _library.SearchAsync(Chat(Member), "discounts"));
        Assert.Null(await _library.ReadAsync(Chat(Member), old.ItemId, 0));
        await Assert.ThrowsAsync<LibraryException>(() => _library.UpdateAsync(admin, tone.ItemId, text: new string('a', 5000)));
    }

    [Fact]
    public async Task Members_read_team_items_but_cannot_change_them()
    {
        var item = await Page(await As(Admin), LibraryScope.Team, "Pricing", "Text.");
        var member = await As(Member);

        Assert.Equal("Text.", await _library.GetTextAsync(member, item.ItemId));
        await Assert.ThrowsAsync<LibraryException>(() => _library.RemoveAsync(member, item.ItemId));
        await Assert.ThrowsAsync<LibraryException>(() => _library.UpdateAsync(member, item.ItemId, name: "Mine now"));
    }

    [Fact]
    public async Task Replacing_and_removing_updates_what_search_finds()
    {
        var admin = await As(Admin);
        var item = await _library.AddDocumentAsync(admin, new LibraryAudience(LibraryScope.Team), "rules.md", Encoding.UTF8.GetBytes("alpha"));
        await _library.ReplaceAsync(admin, item.ItemId, "rules.md", Encoding.UTF8.GetBytes("bravo"));

        Assert.Empty(await _library.SearchAsync(Chat(Member), "alpha"));
        Assert.Single(await _library.SearchAsync(Chat(Member), "bravo"));
        await _library.RemoveAsync(admin, item.ItemId);
        Assert.Empty(await _library.SearchAsync(Chat(Member), "bravo"));
    }

    [Fact]
    public async Task Deleting_a_project_removes_its_items()
    {
        await Page(await As(Admin), LibraryScope.Project, "Contract", "Renewal.", _projectId);

        await _projects.DeleteAsync(_projectId);

        Assert.Empty(await _library.ListAsync(await As(Admin)));
    }

    [Theory]
    [InlineData("\"unclosed AND (")]
    [InlineData("a* OR NEAR(")]
    [InlineData("")]
    public async Task Any_text_is_a_safe_search(string query) =>
        await _library.SearchAsync(Chat(Member), query);

    [Fact]
    public async Task An_unsupported_type_is_refused()
    {
        var ex = await Assert.ThrowsAsync<LibraryException>(async () =>
            await _library.AddDocumentAsync(await As(Admin), LibraryAudience.JustMe, "tool.exe", [1, 2, 3]));
        Assert.Contains("can't be read", ex.Message, StringComparison.Ordinal);
    }
}
