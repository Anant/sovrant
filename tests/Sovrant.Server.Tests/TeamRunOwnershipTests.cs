using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Users;

namespace Sovrant.Server.Tests;

/// <summary>
/// H7 — <c>GET /v1/runs/{id}</c> must not let one user read another user's run.
/// </summary>
public sealed class TeamRunOwnershipTests : IClassFixture<SovrantWebAppFactory>
{
    private readonly SovrantWebAppFactory _factory;
    private readonly HttpClient _client;

    public TeamRunOwnershipTests(SovrantWebAppFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task GetRun_NonOwnerNonMember_GetsNotFound()
    {
        var alice = await IssueAsync($"run-alice-{Guid.NewGuid():N}", "user");
        var bob = await IssueAsync($"run-bob-{Guid.NewGuid():N}", "user");

        var runId = $"run-{Guid.NewGuid():N}";
        var store = _factory.Services.GetRequiredService<IAgentRunStore>();
        await store.CreateAsync(new AgentRunRecord(
            RunId: runId,
            ParentRunId: null,
            TeamId: null,
            MemberId: null,
            WorkspaceId: $"ws-private-{Guid.NewGuid():N}",
            ProjectId: null,
            UserId: bob.user.UserId,
            Kind: "swarm",
            Status: "completed",
            StartedAt: DateTimeOffset.UtcNow));

        // The owner can read it.
        var ownerResp = await Send(HttpMethod.Get, $"/v1/runs/{runId}", bob.plaintext);
        Assert.Equal(HttpStatusCode.OK, ownerResp.StatusCode);

        // An unrelated user cannot — and gets 404, not a 403 that would confirm the run exists.
        var otherResp = await Send(HttpMethod.Get, $"/v1/runs/{runId}", alice.plaintext);
        Assert.Equal(HttpStatusCode.NotFound, otherResp.StatusCode);
    }

    [Fact]
    public async Task GetRun_Admin_CanRead()
    {
        var admin = await IssueAsync($"run-admin-{Guid.NewGuid():N}", "admin");
        var bob = await IssueAsync($"run-bob2-{Guid.NewGuid():N}", "user");

        var runId = $"run-{Guid.NewGuid():N}";
        var store = _factory.Services.GetRequiredService<IAgentRunStore>();
        await store.CreateAsync(new AgentRunRecord(
            RunId: runId,
            ParentRunId: null,
            TeamId: null,
            MemberId: null,
            WorkspaceId: $"ws-private-{Guid.NewGuid():N}",
            ProjectId: null,
            UserId: bob.user.UserId,
            Kind: "swarm",
            Status: "completed",
            StartedAt: DateTimeOffset.UtcNow));

        var resp = await Send(HttpMethod.Get, $"/v1/runs/{runId}", admin.plaintext);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    private async Task<(User user, string plaintext)> IssueAsync(string username, string role)
    {
        var users = _factory.Services.GetRequiredService<IUserService>();
        var tokens = _factory.Services.GetRequiredService<ITokenService>();
        var user = await users.GetAsync(username) ?? await users.CreateAsync(userId: username, role: role);
        var issued = await tokens.IssueAsync(user.UserId, name: "test");
        return (user, issued.Plaintext);
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string token)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _client.SendAsync(req);
    }
}
