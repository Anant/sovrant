using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Client.Remote;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Skills;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Server.Tests;

/// <summary>Phase 146 step 4: the Library and Skills pages of a connected app, against the server's routes.</summary>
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
