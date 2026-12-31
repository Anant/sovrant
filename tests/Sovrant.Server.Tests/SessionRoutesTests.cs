using System.Net;
using System.Net.Http.Headers;
using Sovrant.Runtime.Session;

namespace Sovrant.Server.Tests;

/// <summary>Tests for session management endpoints.</summary>
public sealed class SessionRoutesTests : IClassFixture<SovrantWebAppFactory>
{
    private readonly HttpClient _client;
    private readonly SovrantWebAppFactory _factory;

    public SessionRoutesTests(SovrantWebAppFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private HttpRequestMessage Auth(HttpMethod method, string path)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _factory.TestAdminToken);
        return req;
    }

    [Fact]
    public async Task ListSessions_ReturnsSessionList()
    {
        _factory.SessionStore.Seed("sess-1",
            new SessionEntry("1", DateTimeOffset.UtcNow, "user", "hello"));

        var resp = await _client.SendAsync(Auth(HttpMethod.Get, "/v1/sessions"));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("sess-1", body);
    }

    [Fact]
    public async Task GetSession_ValidId_ReturnsMessages()
    {
        _factory.SessionStore.Seed("test-get",
            new SessionEntry("1", DateTimeOffset.UtcNow, "user", "What is 2+2?"),
            new SessionEntry("2", DateTimeOffset.UtcNow, "assistant", "4"));

        var resp = await _client.SendAsync(Auth(HttpMethod.Get, "/v1/sessions/test-get"));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("\"session_id\":\"test-get\"", body);
        Assert.Contains("What is 2+2?", body);
    }

    [Fact]
    public async Task A_Conversation_Can_Go_Back_To_Sovrants_Own_Engine()
    {
        _factory.SessionStore.Seed("engine-own", new SessionEntry("1", DateTimeOffset.UtcNow, "user", "hello"));
        await _factory.SessionStore.SetEngineAsync("engine-own", "microsoft");
        Assert.Contains("\"engine\":\"microsoft\"", await GetBodyAsync("/v1/sessions/engine-own"));

        Assert.Equal(HttpStatusCode.OK, await PatchAsync("/v1/sessions/engine-own", """{"engine":"sovrant"}"""));

        Assert.Contains("\"engine\":\"sovrant\"", await GetBodyAsync("/v1/sessions/engine-own"));
        Assert.Null(await _factory.SessionStore.GetTitleAsync("engine-own")); // the title was not sent, so it stays
    }

    [Theory]
    [InlineData("""{"engine":"microsoft"}""")] // the admin's choice in Governance, not each person's
    [InlineData("""{"title":" "}""")]
    [InlineData("{}")]
    public async Task A_Conversation_Refuses_Another_Engine_Or_An_Empty_Change(string body) =>
        Assert.Equal(HttpStatusCode.BadRequest, await PatchAsync("/v1/sessions/engine-other", body));

    private async Task<string> GetBodyAsync(string path) =>
        await (await _client.SendAsync(Auth(HttpMethod.Get, path))).Content.ReadAsStringAsync();

    private async Task<HttpStatusCode> PatchAsync(string path, string body)
    {
        using var request = Auth(HttpMethod.Patch, path);
        request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        return (await _client.SendAsync(request)).StatusCode;
    }

    [Fact]
    public async Task The_Remote_Store_Reads_And_Changes_Versions_Through_The_Server()
    {
        using var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _factory.TestAdminToken);
        var remote = new Sovrant.Client.Remote.RemoteSessionStore(new OneClient(http));
        _factory.SessionStore.Seed("versions",
            new SessionEntry("u1", DateTimeOffset.UtcNow, "user", "run it"),
            new SessionEntry("t1", DateTimeOffset.UtcNow, "tool_result", "done") { ToolName = "Bash" },
            new SessionEntry("a1", DateTimeOffset.UtcNow, "assistant", "ok") { Model = "test-model" });

        var version = Assert.Single((await remote.GetVersionsAsync("versions")).Messages);
        Assert.Equal(("u2", 2, 2, "u1"), (version.EntryId, version.Index, version.Count, version.PreviousId));
        Assert.True(await remote.StartVersionAsync("versions", "u1"));
        Assert.True(await remote.ShowVersionAsync("versions", "u1"));
        Assert.False(await remote.ShowVersionAsync("versions", "gone"));
        Assert.Equal(["start", "show", "show"], _factory.SessionStore.VersionChanges.Select(c => c.Action));

        // A connected app sees what versions and export need: ids, models and what Sovrant did.
        var entries = await remote.LoadAsync("versions");
        Assert.Equal(["u1", "t1", "a1"], entries.Select(e => e.Id));
        Assert.Equal(("Bash", "test-model"), (entries[1].ToolName, entries[2].Model));
        Assert.DoesNotContain("tool_result", await GetBodyAsync("/v1/sessions/versions"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{\"entry_id\":\"u1\",\"action\":\"delete\"}")]
    [InlineData("{\"action\":\"start\"}")]
    public async Task A_Version_Change_Needs_A_Message_And_A_Known_Action(string body)
    {
        using var request = Auth(HttpMethod.Post, "/v1/sessions/versions/versions");
        request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        Assert.Equal(HttpStatusCode.BadRequest, (await _client.SendAsync(request)).StatusCode);
    }

    private sealed class OneClient(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    [Fact]
    public async Task GetSession_NotFound_Returns404()
    {
        var resp = await _client.SendAsync(Auth(HttpMethod.Get, "/v1/sessions/nonexistent-session"));

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }

    [Fact]
    public async Task GetSession_InvalidId_Returns400()
    {
        var resp = await _client.SendAsync(Auth(HttpMethod.Get, "/v1/sessions/invalid%20session%20id"));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("Invalid session ID", body);
    }

    [Fact]
    public async Task GetSession_PathTraversalId_Returns400()
    {
        var resp = await _client.SendAsync(Auth(HttpMethod.Get, "/v1/sessions/..%2F..%2Fetc%2Fpasswd"));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task ExportSession_ValidId_ReturnsMarkdown()
    {
        _factory.SessionStore.Seed("export-test",
            new SessionEntry("1", DateTimeOffset.UtcNow, "user", "Hello"),
            new SessionEntry("2", DateTimeOffset.UtcNow, "assistant", "Hi there"));

        var resp = await _client.SendAsync(Auth(HttpMethod.Get, "/v1/sessions/export-test/export"));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("# Session: export-test", body);
        Assert.Contains("## User", body);
        Assert.Contains("## Assistant", body);
    }

    [Fact]
    public async Task ExportSession_InvalidId_Returns400()
    {
        var resp = await _client.SendAsync(Auth(HttpMethod.Get, "/v1/sessions/bad session/export"));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }
}
