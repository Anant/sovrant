using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Sovrant.Server.Tests;

/// <summary>Phase 146 step 4: what the Orchestration page needs from the server.</summary>
public sealed class TeamWorkbenchRoutesTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    private static Uri Route(string path) => new(path, UriKind.Relative);

    private HttpClient Admin()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.TestAdminToken);
        return client;
    }

    [Fact]
    public async Task A_member_made_from_an_agent_gets_its_tools_and_can_be_removed()
    {
        var client = Admin();
        using var made = await client.PostAsJsonAsync(Route("/v1/teams"), new { name = "reviewers" });
        var team = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        using var added = await client.PostAsJsonAsync(Route($"/v1/teams/{team}/members"), new { name = "rev", template = "code-reviewer" });
        var member = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("member_id").GetString()!;

        var members = await client.GetFromJsonAsync<JsonElement>(Route($"/v1/teams/{team}/members"));
        Assert.NotEmpty(members.GetProperty("members")[0].GetProperty("allowed_tools").EnumerateArray());

        using var removed = await client.DeleteAsync(Route($"/v1/teams/{team}/members/{member}"));
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        using var again = await client.DeleteAsync(Route($"/v1/teams/{team}/members/{member}"));
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task An_admin_saves_the_swarm_defaults_and_nonsense_is_refused()
    {
        var client = Admin();

        using var saved = await client.PutAsJsonAsync(Route("/v1/swarm/config"), new { enabled = true, max_concurrent = 3, permissions = "accept-edits" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var read = await client.GetFromJsonAsync<JsonElement>(Route("/v1/swarm/config"));
        Assert.Equal(3, read.GetProperty("max_concurrent").GetInt32());

        using var refused = await client.PutAsJsonAsync(Route("/v1/swarm/config"), new { permissions = "whatever" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task Without_a_token_the_defaults_are_not_read()
    {
        using var response = await factory.CreateClient().GetAsync(Route("/v1/swarm/config"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
