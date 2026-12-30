using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Users;

namespace Sovrant.Server.Tests;

/// <summary>Phase 146 step 3 — an admin manages a Server's Governance settings.</summary>
public sealed class GovernanceRoutesTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Url(string path) => new(path, UriKind.Relative);

    private HttpClient Client(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Theory]
    [InlineData("GET", "/v1/governance")]
    [InlineData("PATCH", "/v1/governance")]
    [InlineData("POST", "/v1/governance/test-command")]
    [InlineData("POST", "/v1/governance/test-path")]
    public async Task AMember_IsRefused(string method, string url)
    {
        var user = await factory.Services.GetRequiredService<IUserService>().CreateAsync(ct: Ct);
        var token = await factory.Services.GetRequiredService<ITokenService>().IssueAsync(user.UserId, "test", ct: Ct);
        using var client = Client(token.Plaintext);
        using var request = new HttpRequestMessage(new HttpMethod(method), Url(url));
        if (method != "GET")
            request.Content = JsonContent.Create(new { command = "ls", path = "/tmp" });

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ASave_ChangesOnlyWhatItNames()
    {
        using var admin = Client(factory.TestAdminToken);
        using var first = await admin.PatchAsJsonAsync(Url("/v1/governance"), new { protected_files = new[] { ".env" } }, Ct);
        first.EnsureSuccessStatusCode();
        using var second = await admin.PatchAsJsonAsync(
            Url("/v1/governance"),
            new { command_rules = new[] { new { program = "npm", subcommand = "publish", action = "Deny" } } }, Ct);
        second.EnsureSuccessStatusCode();

        var now = await admin.GetFromJsonAsync<JsonElement>(Url("/v1/governance"), Ct);
        Assert.Equal(".env", now.GetProperty("protected_files")[0].GetString());
        Assert.Equal("npm", now.GetProperty("command_rules")[0].GetProperty("program").GetString());

        using var tested = await admin.PostAsJsonAsync(Url("/v1/governance/test-command"), new { command = "npm publish" }, Ct);
        var result = await tested.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("Blocked", result.GetProperty("outcome").GetString());
    }

    [Theory]
    [InlineData("""{ "level": "lax" }""")]
    [InlineData("""{ "secret_patterns": ["("] }""")]
    [InlineData("""{ "engine": "other" }""")]
    [InlineData("""{ "allowed_locations": ["/srv/site"] }""")]
    public async Task WhatTheServerCantHonour_IsRefused(string body)
    {
        using var admin = Client(factory.TestAdminToken);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var response = await admin.PatchAsync(Url("/v1/governance"), content, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
