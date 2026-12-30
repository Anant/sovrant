using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Server.Tests;

/// <summary>Phase 169 - <c>/v1/team-skills</c> over the real SQLite store.</summary>
public sealed class TeamSkillRoutesTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task A_person_adds_their_own_and_nobody_else_sees_it()
    {
        var (alice, bob) = (await IssueAsync(), await IssueAsync());

        var added = await Send(HttpMethod.Post, "/v1/team-skills", alice.Token,
            JsonContent.Create(new { name = "notes", description = "Writes notes.", instructions = "Do it." }));
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var id = (await Json(added)).GetProperty("skill_id").GetString()!;

        Assert.Equal(1, (await Json(await Send(HttpMethod.Get, "/v1/team-skills", alice.Token))).GetProperty("skills").GetArrayLength());
        Assert.Equal(0, (await Json(await Send(HttpMethod.Get, "/v1/team-skills", bob.Token))).GetProperty("skills").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Get, $"/v1/team-skills/{id}", bob.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(HttpMethod.Delete, $"/v1/team-skills/{id}", bob.Token)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent,
            (await Send(HttpMethod.Put, "/v1/sessions/skill-chat/skills", alice.Token, JsonContent.Create(new { skills = new[] { id } }))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, $"/v1/team-skills/{id}", alice.Token)).StatusCode);
    }

    [Fact]
    public async Task Only_a_server_admin_allows_scripts()
    {
        var (owner, member, admin) = (await IssueAsync(), await IssueAsync(), await IssueAsync("admin"));
        var workspaces = factory.Services.GetRequiredService<IWorkspaceService>();
        var team = (await workspaces.CreateTeamWorkspaceAsync("Skills", $"skills-{Guid.NewGuid():N}", owner.User)).WorkspaceId;
        await workspaces.AddMemberAsync(team, member.User, WorkspaceRole.Member);

        var zip = Zip(("SKILL.md", "---\nname: tool\ndescription: Runs.\n---\nRun it."), ("scripts/run.py", "print(1)"));
        var added = await Send(HttpMethod.Post, $"/v1/team-skills/zip?workspace_id={team}", member.Token, new ByteArrayContent(zip));
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var url = $"/v1/team-skills/{(await Json(added)).GetProperty("skill_id").GetString()}/scripts?workspace_id={team}";

        var refused = await Send(HttpMethod.Put, url, member.Token, JsonContent.Create(new { allowed = true }));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        // Running a script takes the server, so owning the workspace isn't enough, and the member's own skill stays theirs.
        var byOwner = await Send(HttpMethod.Put, url, owner.Token, JsonContent.Create(new { allowed = true }));
        Assert.Equal(HttpStatusCode.NotFound, byOwner.StatusCode);

        // A server admin needs no membership: they find it from their own workspace.
        var own = url.Split('?')[0];
        var allowed = await Send(HttpMethod.Put, own, admin.Token, JsonContent.Create(new { allowed = true }));
        Assert.Equal(admin.User, (await Json(allowed)).GetProperty("scripts_allowed_by").GetString());
    }

    [Fact]
    public async Task A_refused_file_and_the_old_route_are_explained()
    {
        var alice = await IssueAsync();

        var zip = Zip(("SKILL.md", "---\nname: bad\ndescription: d\n---\nx"), ("tool.exe", "MZ\u0000\u0001"));
        var refused = await Send(HttpMethod.Post, "/v1/team-skills/zip", alice.Token, new ByteArrayContent(zip));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("tool.exe", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync(new Uri("/v1/team-skills", UriKind.Relative))).StatusCode);
    }

    private static byte[] Zip(params (string Path, string Text)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, text) in files)
            {
                using var to = zip.CreateEntry(path).Open();
                to.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        return buffer.ToArray();
    }

    private async Task<(string User, string Token)> IssueAsync(string role = "user")
    {
        var users = factory.Services.GetRequiredService<IUserService>();
        var user = await users.CreateAsync(userId: $"skill-{Guid.NewGuid():N}", role: role);
        var workspaces = factory.Services.GetRequiredService<IWorkspaceService>();
        if (await workspaces.GetPersonalAsync(user.UserId) is null)
            await workspaces.CreatePersonalWorkspaceAsync(user.UserId);
        var token = await factory.Services.GetRequiredService<ITokenService>().IssueAsync(user.UserId, name: "test");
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
