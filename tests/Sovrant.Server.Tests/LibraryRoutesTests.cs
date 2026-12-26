using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Users;

namespace Sovrant.Server.Tests;

/// <summary>Phase 169 — <c>/v1/library</c> over the real SQLite Library.</summary>
public sealed class LibraryRoutesTests : IClassFixture<SovrantWebAppFactory>
{
    private readonly SovrantWebAppFactory _factory;
    private readonly HttpClient _client;

    public LibraryRoutesTests(SovrantWebAppFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task A_person_adds_reads_and_removes_their_own_and_nobody_else_sees_it()
    {
        var alice = await TokenAsync();
        var bob = await TokenAsync();

        var page = await Send(HttpMethod.Post, "/v1/library/pages", alice, JsonContent.Create(new { name = "Tone", text = "Sign off with Cheers." }));
        Assert.Equal(HttpStatusCode.Created, page.StatusCode);
        var id = (await Json(page)).GetProperty("item_id").GetString()!;

        var file = await Send(HttpMethod.Post, "/v1/library/documents?file_name=rules.md", alice,
            new ByteArrayContent(Encoding.UTF8.GetBytes("Discounts start at 250 seats.")));
        Assert.Equal(HttpStatusCode.Created, file.StatusCode);

        Assert.Equal(2, (await Json(await Send(HttpMethod.Get, "/v1/library", alice))).GetProperty("items").GetArrayLength());
        Assert.Equal(0, (await Json(await Send(HttpMethod.Get, "/v1/library", bob))).GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Get, $"/v1/library/{id}/text", bob)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Delete, $"/v1/library/{id}", bob)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Patch, $"/v1/library/{id}", alice, JsonContent.Create(new { use = "off" }))).StatusCode);
        Assert.Equal("Sign off with Cheers.", (await Json(await Send(HttpMethod.Get, $"/v1/library/{id}/text", alice))).GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/v1/library/{id}", alice)).StatusCode);
    }

    [Fact]
    public async Task Another_persons_workspace_is_refused_and_bad_input_is_explained()
    {
        var (alice, bob) = (await TokenAsync(), await IssueAsync());

        var theirs = $"/v1/library?workspace_id=ws-personal-{bob.User}";
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Get, theirs, alice)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Send(HttpMethod.Post, "/v1/library/documents?file_name=tool.exe", alice, new ByteArrayContent([1, 2]))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync(new Uri("/v1/library", UriKind.Relative))).StatusCode);
    }

    private async Task<string> TokenAsync() => (await IssueAsync()).Token;

    private async Task<(string User, string Token)> IssueAsync()
    {
        var users = _factory.Services.GetRequiredService<IUserService>();
        var user = await users.CreateAsync(userId: $"lib-{Guid.NewGuid():N}");
        var workspaces = _factory.Services.GetRequiredService<Sovrant.Runtime.Workspaces.IWorkspaceService>();
        if (await workspaces.GetPersonalAsync(user.UserId) is null)
            await workspaces.CreatePersonalWorkspaceAsync(user.UserId);
        var token = await _factory.Services.GetRequiredService<ITokenService>().IssueAsync(user.UserId, name: "test");
        return (user.UserId, token.Plaintext);
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string url, string token, HttpContent? body = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _client.SendAsync(request);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
}
