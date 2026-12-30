using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Server.Tests;

/// <summary>Phase 146 step 2 — an admin manages a Server's code folders.</summary>
public sealed class CodeFolderRoutesTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Url(string path) => new(path, UriKind.Relative);

    private HttpClient Client(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<(string UserId, HttpClient Client)> MemberAsync()
    {
        var user = await factory.Services.GetRequiredService<IUserService>().CreateAsync(ct: Ct);
        var token = await factory.Services.GetRequiredService<ITokenService>().IssueAsync(user.UserId, "test", ct: Ct);
        return (user.UserId, Client(token.Plaintext));
    }

    private static object Settings(string[] folders, object use) => new { folders, use };

    [Theory]
    [InlineData("GET", "/v1/governance/code-folders")]
    [InlineData("PUT", "/v1/governance/code-folders")]
    [InlineData("GET", "/v1/users/someone/disk-folders")]
    [InlineData("PUT", "/v1/users/someone/disk-folders")]
    public async Task AMember_IsRefused(string method, string url)
    {
        var (_, client) = await MemberAsync();
        using var _client = client;
        using var request = new HttpRequestMessage(new HttpMethod(method), Url(url));
        if (method == "PUT")
            request.Content = JsonContent.Create(new { folders = Array.Empty<string>(), use = new { } });

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AnAdmin_AddsAFolder_AndSaysWhoUsesIt()
    {
        var folder = Directory.CreateTempSubdirectory("sovrant-code-").FullName;
        try
        {
            var (userId, member) = await MemberAsync();
            using var _member = member;
            using var admin = Client(factory.TestAdminToken);
            var workspace = await factory.Services.GetRequiredService<IWorkspaceService>().CreatePersonalWorkspaceAsync(userId, Ct);
            var project = await factory.Services.GetRequiredService<IProjectService>()
                .CreateAsync(workspace.WorkspaceId, "Site", "site", creatorUserId: userId, ct: Ct);

            using var added = await admin.PutAsJsonAsync(Url("/v1/governance/code-folders"), Settings([folder], new { }), Ct);
            added.EnsureSuccessStatusCode();

            using var forProject = await admin.PutAsJsonAsync(
                Url($"/v1/projects/{project.ProjectId}/disk-folders"), new { folders = new[] { folder }, save_here = folder }, Ct);
            forProject.EnsureSuccessStatusCode();
            using var forPerson = await admin.PutAsJsonAsync(
                Url($"/v1/users/{userId}/disk-folders"), new { folders = new[] { folder } }, Ct);
            forPerson.EnsureSuccessStatusCode();

            var now = await admin.GetFromJsonAsync<JsonElement>(Url("/v1/governance/code-folders"), Ct);
            Assert.Equal(folder, now.GetProperty("folders")[0].GetProperty("path").GetString());
            var use = now.GetProperty("use");
            Assert.Equal(folder, use.GetProperty("projects").GetProperty(project.ProjectId).GetProperty("new_files").GetString());
            Assert.Equal(folder, use.GetProperty("people").GetProperty(userId).GetProperty("folders")[0].GetString());
            Assert.Contains(now.GetProperty("projects").EnumerateArray(), p => p.GetProperty("project_id").GetString() == project.ProjectId);

            // What was given is what the project now sees.
            var seen = await member.GetFromJsonAsync<JsonElement>(Url($"/v1/projects/{project.ProjectId}/disk-folders"), Ct);
            // Someone who is not an admin is shown names, not places on the server.
            Assert.Equal(Path.GetFileName(folder), seen.GetProperty("folders")[0].GetString());

            // A member still can't change them.
            using var refused = await member.PutAsJsonAsync(
                Url($"/v1/projects/{project.ProjectId}/disk-folders"), new { folders = Array.Empty<string>() }, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task AFolderOutsideTheCodeFolders_CannotBeGiven()
    {
        var (userId, member) = await MemberAsync();
        member.Dispose();
        using var admin = Client(factory.TestAdminToken);

        using var response = await admin.PutAsJsonAsync(
            Url($"/v1/users/{userId}/disk-folders"), new { folders = new[] { Path.Combine(Path.GetTempPath(), "not-a-code-folder") } }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ASystemFolder_CannotBeACodeFolder()
    {
        using var admin = Client(factory.TestAdminToken);
        var system = OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.Windows) : "/etc";

        using var response = await admin.PutAsJsonAsync(Url("/v1/governance/code-folders"), Settings([system], new { }), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
