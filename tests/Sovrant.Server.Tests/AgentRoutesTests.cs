using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Sovrant.Agents.Shared;
using Sovrant.Agents.Templates;

namespace Sovrant.Server.Tests;

/// <summary>Phase 146 step 4: agent definitions over the API.</summary>
public sealed class AgentRoutesTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    private static Uri Route(string path) => new(path, UriKind.Relative);

    private HttpClient Admin()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.TestAdminToken);
        return client;
    }

    [Fact]
    public async Task An_admin_adds_changes_and_removes_an_agent()
    {
        var client = Admin();
        var agent = new { name = "release-notes", description = "Writes notes", role = "General", recommended_level = "Standard", system_prompt = "Write release notes." };

        using (var added = await client.PostAsJsonAsync(Route("/v1/agents"), agent))
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        using (var twice = await client.PostAsJsonAsync(Route("/v1/agents"), agent))
            Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        using (var changed = await client.PutAsJsonAsync(Route("/v1/agents/release-notes"), new { system_prompt = "Be brief." }))
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        var read = await client.GetFromJsonAsync<AgentTemplate>(Route("/v1/agents/release-notes"), AgentWorkbenchJson.Options);
        Assert.Equal("Be brief.", read!.SystemPrompt);
        Assert.False(read.IsBuiltIn);

        using (var removed = await client.DeleteAsync(Route("/v1/agents/release-notes")))
            Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using var gone = await client.GetAsync(Route("/v1/agents/release-notes"));
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Theory]
    [InlineData("templates")]
    [InlineData("Has Spaces")]
    [InlineData("../up")]
    public async Task A_name_that_is_not_a_plain_name_is_refused(string name)
    {
        using var response = await Admin().PostAsJsonAsync(Route("/v1/agents"), new { name, system_prompt = "x" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Without_a_token_nothing_is_listed_or_run()
    {
        var client = factory.CreateClient();

        using var list = await client.GetAsync(Route("/v1/agents"));
        using var run = await client.PostAsJsonAsync(Route("/v1/agents/anything/runs"), new { prompt = "hi" });

        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, run.StatusCode);
    }
}
