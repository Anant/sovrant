using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.Middleware;

namespace Sovrant.Server.Tests;

/// <summary>Server used on its own: saved files, provider access, saved settings and browser access.</summary>
public sealed class HeadlessServerTests : IClassFixture<SovrantWebAppFactory>
{
    private readonly SovrantWebAppFactory _factory;
    private readonly HttpClient _client;

    public HeadlessServerTests(SovrantWebAppFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
        _client = factory.CreateClient();
    }

    private T Service<T>() where T : notnull => _factory.Services.GetRequiredService<T>();

    private async Task<HttpResponseMessage> SendAsync(string token, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    private async Task<(string UserId, string Token)> MemberAsync()
    {
        _ = _factory.TestAdminToken;
        var userId = $"member-{Guid.NewGuid():N}@example.test";
        await Service<Sovrant.Runtime.Users.IUserService>().CreateAsync(role: "user", userId: userId);
        var token = await Service<ITokenService>().IssueAsync(userId, name: "test", expiresAt: DateTimeOffset.UtcNow.AddDays(1));
        return (userId, token.Plaintext);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SavedFiles_AreListedAndDownloaded_UnderEitherFolderName(bool folderHasName)
    {
        var token = _factory.TestAdminToken;
        var workspace = await Service<IWorkspaceService>().CreateTeamWorkspaceAsync("Team Files", "team-" + Guid.NewGuid().ToString("N"), Environment.UserName);
        var store = Service<IArtifactStore>();
        var run = "run-" + Guid.NewGuid().ToString("N");
        var handle = await store.CreateRunScopeAsync(new ArtifactScope
        {
            WorkspaceId = workspace.WorkspaceId,
            WorkspaceName = folderHasName ? workspace.Name : null,
            RunId = run,
        });
        await store.WriteAsync(handle, "report.md", new MemoryStream(Encoding.UTF8.GetBytes("# hi")));
        var query = $"?workspace_id={workspace.WorkspaceId}";

        using var list = await SendAsync(token, HttpMethod.Get, "/v1/artifacts" + query);
        Assert.Contains("report.md", await list.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var file = await SendAsync(token, HttpMethod.Get, $"/v1/artifacts/{run}/report.md{query}");
        Assert.Equal("# hi", await file.Content.ReadAsStringAsync());

        using var zip = await SendAsync(token, HttpMethod.Get, $"/v1/artifacts/{run}.zip{query}");
        Assert.Equal(HttpStatusCode.OK, zip.StatusCode);

        using var deleted = await SendAsync(token, HttpMethod.Delete, $"/v1/artifacts/{run}{query}");
        using var after = await SendAsync(token, HttpMethod.Get, $"/v1/artifacts/{run}/report.md{query}");
        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
    }

    [Fact]
    public async Task AMember_MayOnlyRunOnAProviderTheirWorkspaceAllows()
    {
        var (userId, token) = await MemberAsync();
        var chat = new { messages = new[] { new { role = "user", content = "hello" } } };
        var settings = Service<IWorkspaceSettingsStore>();
        await settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.PersonalDefaultProfileIds, "");

        using var refused = await SendAsync(token, HttpMethod.Post, "/v1/chat/completions", chat);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.False(await Service<ProviderAccess>().IsAllowedAsync(userId, null, default));

        var id = "shared-" + Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        var address = Service<SovrantConfig>().BaseUrl?.ToString() ?? "https://api.example.com/v1";
        await Service<IProviderProfileStore>().CreateAsync(new ProviderProfile(
            id, Environment.UserName, "Shared", "OpenAI-compatible", address, null, null, "none", now, now));
        await settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.PersonalDefaultProfileIds, id);

        using var allowed = await SendAsync(token, HttpMethod.Post, "/v1/chat/completions", chat);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task SettingsChangedOverTheApi_AreSaved()
    {
        using var response = await SendAsync(_factory.TestAdminToken, HttpMethod.Put, "/v1/config", new { model = "saved-model" });
        response.EnsureSuccessStatusCode();

        Assert.Equal("saved-model", Service<SovrantConfig>().Model);
        Assert.Equal("saved-model", await Service<IWorkspaceSettingsStore>().GetGlobalAsync("server.model"));
    }

    [Fact]
    public async Task ABrowserOnAnotherAddress_MayPatch()
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/v1/sessions/abc");
        request.Headers.Add("Origin", "http://localhost:5173");
        request.Headers.Add("Access-Control-Request-Method", "PATCH");

        using var response = await _client.SendAsync(request);

        Assert.Contains("PATCH", string.Join(',', response.Headers.GetValues("Access-Control-Allow-Methods")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("localhost", false)]
    [InlineData("*", true)]
    [InlineData("0.0.0.0", true)]
    public void Server_ListensOnThisMachineOnly_UnlessTold(string? bind, bool everyInterface)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(o => ListenAddress.Listen(o, bind, 0));
        using var app = builder.Build();
        app.Start();
        var addresses = app.Urls;

        Assert.Equal(everyInterface, addresses.Any(a => a.Contains("[::]", StringComparison.Ordinal) || a.Contains("0.0.0.0", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task AFailedTurn_IsNotASuccessfulEmptyReply()
    {
        _factory.Runtime.Failure = "No model is set.";
        try
        {
            using var response = await SendAsync(_factory.TestAdminToken, HttpMethod.Post, "/v1/chat/completions",
                new { messages = new[] { new { role = "user", content = "hello" } } });

            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.Contains("No model is set.", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        finally
        {
            _factory.Runtime.Failure = null;
        }
    }
}
