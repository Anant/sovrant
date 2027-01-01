using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Client.Remote;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Memory;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Skills;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Server.Tests;

/// <summary>Phase 146 step 4: the Library, Skills and Memory pages of a connected app, against the server's routes.</summary>
public sealed class RemoteKnowledgeTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    [Fact]
    public async Task The_Library_Works_Through_The_Server()
    {
        var (me, http) = await SignInAsync();
        var library = new RemoteLibraryService(new OneClient(http), factory.Services.GetServices<ILibraryTextExtractor>());
        var viewer = (await library.ViewerAsync(me, WorkspaceIdentity.DefaultPersonalFor(me)))!;
        Assert.Equal(WorkspaceRole.Owner, viewer.Role);
        Assert.Contains(".md", library.Extensions);

        var page = await library.AddPageAsync(viewer, LibraryAudience.JustMe, "Style", "Short sentences.");
        await library.AddDocumentAsync(viewer, LibraryAudience.JustMe, "notes.md", Encoding.UTF8.GetBytes("# Notes"));
        var changed = await library.UpdateAsync(viewer, page.ItemId, use: LibraryUse.Always);

        Assert.Equal((LibraryUse.Always, me), (changed.Use, changed.OwnerUserId));
        Assert.True(LibraryAccess.CanManage(viewer, changed));
        Assert.Equal("Short sentences.", await library.GetTextAsync(viewer, page.ItemId));
        await library.RemoveAsync(viewer, page.ItemId);
        Assert.Equal("notes.md", Assert.Single(await library.ListAsync(viewer)).FileName);
        await Assert.ThrowsAsync<LibraryException>(() => library.AddDocumentAsync(viewer, LibraryAudience.JustMe, "tool.exe", [1, 2]));
    }

    [Fact]
    public async Task Team_Skills_Work_Through_The_Server()
    {
        var (me, http) = await SignInAsync();
        var library = new RemoteLibraryService(new OneClient(http), []);
        var skills = new RemoteSkillService(new OneClient(http));
        var viewer = (await library.ViewerAsync(me, WorkspaceIdentity.DefaultPersonalFor(me)))!;
        var upload = SkillFileChecks.Check(
        [
            ("SKILL.md", Encoding.UTF8.GetBytes("---\nname: release-notes\ndescription: Write release notes.\n---\n\nBe brief.\n")),
            ("scripts/count.sh", Encoding.UTF8.GetBytes("wc -l\n")),
        ]);

        var added = await skills.AddAsync(viewer, LibraryAudience.JustMe, upload, SkillSourceKind.Upload);
        var files = await skills.FilesAsync(viewer, added.SkillId);

        Assert.Equal("Be brief.", added.Instructions);
        Assert.True(skills.CanManage(viewer, added));
        Assert.Equal("wc -l\n", Encoding.UTF8.GetString(files.Single(f => f.IsScript).Content));
        Assert.Equal(SkillUse.Fits, (await skills.SetUseAsync(viewer, added.SkillId, SkillUse.Fits)).Use);

        // The picker in a chat offers it, and remembers what was added.
        var chat = (await library.ChatAsync(me, "picker", viewer.WorkspaceId))!;
        Assert.Equal(added.SkillId, Assert.Single(await skills.ForChatAsync(chat)).SkillId);
        await skills.SetSessionSkillsAsync("picker", [added.SkillId]);
        Assert.Equal([added.SkillId], await skills.SessionSkillsAsync("picker"));

        await skills.RemoveAsync(viewer, added.SkillId);
        Assert.Empty(await skills.ListAsync(viewer));
    }

    [Fact]
    public async Task Memory_Is_Each_Persons_Own_Through_The_Server()
    {
        var (me, http) = await SignInAsync();
        var (_, other) = await SignInAsync();
        var store = factory.Services.GetRequiredService<IMemoryStore>();
        var pattern = new LearnedPattern
        {
            Id = $"p-{Guid.NewGuid():N}",
            Pattern = "Run the tests first.",
            Project = Directory.GetCurrentDirectory(),
            SourceSession = "s1",
            Confidence = 0.8,
            CreatedAt = DateTimeOffset.UtcNow,
            LastUsed = DateTimeOffset.UtcNow,
            OwnerUserId = me,
        };
        await store.SavePatternAsync(pattern);

        using var added = await http.PostAsJsonAsync(Route("/v1/users/me/memory"), new { content = "I like short answers." });
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var notes = await http.GetFromJsonAsync<JsonElement>(Route("/v1/users/me/memory"));
        Assert.Equal(1, notes.GetProperty("total").GetInt32());
        var patterns = await http.GetFromJsonAsync<JsonElement>(Route("/v1/users/me/memory?kind=patterns&q=tests"));
        Assert.Equal(1, patterns.GetProperty("total").GetInt32());

        // Someone else neither sees nor removes it.
        var theirs = await other.GetFromJsonAsync<JsonElement>(Route("/v1/users/me/memory?kind=patterns"));
        Assert.Equal(0, theirs.GetProperty("total").GetInt32());
        using var refused = await other.DeleteAsync(Route($"/v1/users/me/memory/{pattern.Id}?kind=patterns"));
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        using var removed = await http.DeleteAsync(Route($"/v1/users/me/memory/{pattern.Id}?kind=patterns"));
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
    }

    [Fact]
    public async Task A_Private_Note_Stays_Private_In_A_Shared_Project()
    {
        var (me, http) = await SignInAsync();
        var (them, other) = await SignInAsync();
        var workspaces = factory.Services.GetRequiredService<IWorkspaceService>();
        var team = await workspaces.CreateTeamWorkspaceAsync("Notes team", $"notes-{Guid.NewGuid():N}", me);
        await workspaces.AddMemberAsync(team.WorkspaceId, them, WorkspaceRole.Member);
        var project = await factory.Services.GetRequiredService<IProjectService>()
            .CreateAsync(team.WorkspaceId, "Shared", $"shared-{Guid.NewGuid():N}", creatorUserId: me);

        using var shared = await http.PostAsJsonAsync(Route($"/v1/projects/{project.ProjectId}/memory"), new { content = "Ship on Friday." });
        using var secret = await http.PostAsJsonAsync(Route($"/v1/workspaces/{team.WorkspaceId}/memory"),
            new { layer = "note", content = "Only mine.", is_private = true });
        Assert.Equal(HttpStatusCode.Created, secret.StatusCode);

        var seen = await other.GetStringAsync(Route($"/v1/projects/{project.ProjectId}/memory"));
        Assert.Contains("Ship on Friday.", seen, StringComparison.Ordinal);
        Assert.DoesNotContain("Only mine.", seen, StringComparison.Ordinal);
        Assert.Contains("Only mine.", await http.GetStringAsync(Route($"/v1/projects/{project.ProjectId}/memory")), StringComparison.Ordinal);
    }

    private static Uri Route(string path) => new(path, UriKind.Relative);

    private async Task<(string User, HttpClient Client)> SignInAsync()
    {
        var user = await factory.Services.GetRequiredService<IUserService>().CreateAsync(userId: $"rk-{Guid.NewGuid():N}");
        var workspaces = factory.Services.GetRequiredService<IWorkspaceService>();
        if (await workspaces.GetPersonalAsync(user.UserId) is null)
            await workspaces.CreatePersonalWorkspaceAsync(user.UserId);
        var token = await factory.Services.GetRequiredService<ITokenService>().IssueAsync(user.UserId, name: "test");
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Plaintext);
        return (user.UserId, client);
    }

    private sealed class OneClient(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
}
