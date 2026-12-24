using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Server.Tests;

/// <summary>Workspace routes act only on the workspace named in the URL, with the right role.</summary>
public sealed class WorkspaceScopingTests : IClassFixture<SovrantWebAppFactory>
{
    private readonly SovrantWebAppFactory _factory;
    private readonly HttpClient _client;

    public WorkspaceScopingTests(SovrantWebAppFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Member_CannotRename_Or_TouchAnotherWorkspacesMemory()
    {
        var (owner, _) = await IssueAsync($"ws-owner-{Guid.NewGuid():N}");
        var (member, memberToken) = await IssueAsync($"ws-member-{Guid.NewGuid():N}");
        var svc = _factory.Services.GetRequiredService<IWorkspaceService>();
        var shared = await svc.CreateTeamWorkspaceAsync("Shared", $"shared-{Guid.NewGuid():N}", owner);
        await svc.AddMemberAsync(shared.WorkspaceId, member, WorkspaceRole.Member);
        var other = await svc.CreateTeamWorkspaceAsync("Other", $"other-{Guid.NewGuid():N}", owner);
        var memoryId = $"mem-{Guid.NewGuid():N}";
        await svc.SaveMemoryAsync(new WorkspaceMemoryEntry
        {
            MemoryId = memoryId,
            WorkspaceId = other.WorkspaceId,
            Layer = "semantic",
            Content = "original",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        });

        var rename = await Send(HttpMethod.Put, $"/v1/workspaces/{shared.WorkspaceId}", memberToken, new { name = "Renamed" });
        Assert.Equal(HttpStatusCode.Forbidden, rename.StatusCode);

        var overwrite = await Send(HttpMethod.Post, $"/v1/workspaces/{shared.WorkspaceId}/memory", memberToken,
            new { memory_id = memoryId, layer = "semantic", content = "changed" });
        Assert.Equal(HttpStatusCode.NotFound, overwrite.StatusCode);

        var delete = await Send(HttpMethod.Delete, $"/v1/workspaces/{shared.WorkspaceId}/memory/{memoryId}", memberToken);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);

        var entry = Assert.Single(await svc.ListMemoryAsync(other.WorkspaceId), m => m.MemoryId == memoryId);
        Assert.Equal("original", entry.Content);
    }

    private async Task<(string UserId, string Token)> IssueAsync(string username)
    {
        var users = _factory.Services.GetRequiredService<IUserService>();
        var tokens = _factory.Services.GetRequiredService<ITokenService>();
        var user = await users.CreateAsync(userId: username, role: "user");
        return (user.UserId, (await tokens.IssueAsync(user.UserId, name: "test")).Plaintext);
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = JsonContent.Create(body);
        return _client.SendAsync(req);
    }
}
