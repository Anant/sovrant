using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Server.Tests;

/// <summary>Phase 146 step 3 — an admin manages a Server's providers and what each workspace allows.</summary>
public sealed class ProviderRoutesTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    private const string Key = "sk-provider-routes-test-key";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Url(string path) => new(path, UriKind.Relative);

    private HttpClient Client(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<HttpClient> MemberAsync()
    {
        var user = await factory.Services.GetRequiredService<IUserService>().CreateAsync(ct: Ct);
        return Client((await factory.Services.GetRequiredService<ITokenService>().IssueAsync(user.UserId, "test", ct: Ct)).Plaintext);
    }

    private static object Draft(string name) =>
        new { name, kind = "OpenAI", base_url = "https://api.example.com/v1", api_key = Key };

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, body);
        Assert.DoesNotContain(Key, body, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    [Theory]
    [InlineData("GET", "/v1/providers")]
    [InlineData("POST", "/v1/providers")]
    [InlineData("PUT", "/v1/providers/x")]
    [InlineData("DELETE", "/v1/providers/x")]
    [InlineData("POST", "/v1/providers/x/test")]
    [InlineData("GET", "/v1/providers/x/models")]
    [InlineData("PUT", "/v1/providers/default-set")]
    [InlineData("GET", "/v1/workspaces/ws/providers")]
    [InlineData("PUT", "/v1/workspaces/ws/providers")]
    [InlineData("GET", "/v1/workspaces?all=true")]
    public async Task AMember_IsRefused(string method, string url)
    {
        using var member = await MemberAsync();
        using var request = new HttpRequestMessage(new HttpMethod(method), Url(url));
        if (method is "PUT" or "POST")
            request.Content = JsonContent.Create(new { provider_ids = Array.Empty<string>() });

        using var response = await member.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AnAdmin_AddsChangesAllowsAndRemoves_WithoutEverSeeingTheKey()
    {
        using var admin = Client(factory.TestAdminToken);
        var team = await factory.Services.GetRequiredService<IWorkspaceService>()
            .CreateTeamWorkspaceAsync("Ops", $"ops-{Guid.NewGuid():N}", Environment.GetEnvironmentVariable("SOVRANT_USER_ID") ?? Environment.UserName, Ct);

        using var added = await admin.PostAsJsonAsync(Url("/v1/providers"), Draft("Routes"), Ct);
        var provider = await JsonAsync(added);
        var id = provider.GetProperty("id").GetString()!;
        Assert.True(provider.GetProperty("has_key").GetBoolean());

        using var again = await admin.PostAsJsonAsync(Url("/v1/providers"), Draft("Routes"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);

        using var allowed = await admin.PutAsJsonAsync(
            Url($"/v1/workspaces/{team.WorkspaceId}/providers"), new { provider_ids = new[] { id } }, Ct);
        await JsonAsync(allowed);
        using var listed = await admin.GetAsync(Url($"/v1/providers/{id}"), Ct);
        Assert.Equal(team.WorkspaceId, (await JsonAsync(listed)).GetProperty("team_workspace_ids")[0].GetString());

        // Another host needs the key typed again; the same host does not.
        using var moved = await admin.PutAsJsonAsync(Url($"/v1/providers/{id}"), new { base_url = "https://elsewhere.example.net/v1" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, moved.StatusCode);
        using var tested = await admin.PostAsJsonAsync(Url($"/v1/providers/{id}/test"), new { base_url = "https://elsewhere.example.net/v1" }, Ct);
        Assert.False((await JsonAsync(tested)).GetProperty("ok").GetBoolean());
        using var renamed = await admin.PutAsJsonAsync(Url($"/v1/providers/{id}"), new { name = "Renamed", base_url = "https://api.example.com/v2" }, Ct);
        Assert.Equal("Renamed", (await JsonAsync(renamed)).GetProperty("name").GetString());

        using var removed = await admin.DeleteAsync(Url($"/v1/providers/{id}"), Ct);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using var left = await admin.GetAsync(Url($"/v1/workspaces/{team.WorkspaceId}/providers"), Ct);
        Assert.Equal(0, (await JsonAsync(left)).GetProperty("provider_ids").GetArrayLength());
    }

    [Fact]
    public async Task AnAdmin_ListsEveryWorkspace()
    {
        using var member = await MemberAsync();
        using var admin = Client(factory.TestAdminToken);

        using var response = await admin.GetAsync(Url("/v1/workspaces?all=true"), Ct);
        using var own = await admin.GetAsync(Url("/v1/workspaces"), Ct);

        Assert.True((await JsonAsync(response)).GetProperty("workspaces").GetArrayLength()
            >= (await JsonAsync(own)).GetProperty("workspaces").GetArrayLength());
    }
}
