using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Server.Tests;

/// <summary>
/// Phase 149 — Team/Private projects, the Lead, project-scoped folders, moving a conversation between projects,
/// and what deleting a project removes. Real SQLite (the factory isolates the DB); the session store is the real one
/// here, because a move reads the conversation's current project and owner from it.
/// </summary>
public sealed class ProjectVisibilityRoutesTests : IClassFixture<SovrantWebAppFactory>
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public ProjectVisibilityRoutesTests(SovrantWebAppFactory factory)
    {
        _factory = factory.WithWebHostBuilder(b => b.ConfigureServices(services =>
        {
            services.RemoveAll<ISessionStore>();
            // The real SQLite store (internal to Sovrant.Runtime), so a move reads the conversation's project and owner from the database.
            services.AddSingleton<ISessionStore>(sp => (ISessionStore)Activator.CreateInstance(
                typeof(ISessionStore).Assembly.GetType("Sovrant.Runtime.Storage.SqliteSessionStore", throwOnError: true)!,
                sp.GetRequiredService<SqliteStorageProvider>())!);
        }));
        _client = _factory.CreateClient();
    }

    private sealed record Person(string Id, string Token);

    /// <summary>A workspace with a Lead (workspace Member), a plain member, a workspace Admin and an outsider.</summary>
    private sealed record Team(string WorkspaceId, Person Lead, Person Member, Person Admin, Person Outsider);

    private async Task<Team> NewTeamAsync()
    {
        var lead = await NewPersonAsync();
        var member = await NewPersonAsync();
        var admin = await NewPersonAsync();
        var outsider = await NewPersonAsync();
        var workspaces = _factory.Services.GetRequiredService<IWorkspaceService>();
        var ws = await workspaces.CreateTeamWorkspaceAsync("Engineering", $"eng-{Guid.NewGuid():N}", admin.Id);
        await workspaces.AddMemberAsync(ws.WorkspaceId, lead.Id, WorkspaceRole.Member);
        await workspaces.AddMemberAsync(ws.WorkspaceId, member.Id, WorkspaceRole.Member);
        return new Team(ws.WorkspaceId, lead, member, admin, outsider);
    }

    private async Task<Person> NewPersonAsync()
    {
        var users = _factory.Services.GetRequiredService<IUserService>();
        var tokens = _factory.Services.GetRequiredService<ITokenService>();
        var id = $"p149-{Guid.NewGuid():N}@example.com";
        var user = await users.CreateAsync(userId: id, role: "user");
        var issued = await tokens.IssueAsync(user.UserId, name: "test");
        return new Person(user.UserId, issued.Plaintext);
    }

    private async Task<string> CreateProjectAsync(Team team, Person by, string name, string visibility = "team")
    {
        var resp = await Send(HttpMethod.Post, $"/v1/workspaces/{team.WorkspaceId}/projects", by,
            Json(new { name, slug = $"{name.ToLowerInvariant().Replace(' ', '-')}-{Guid.NewGuid():N}"[..30], visibility }));
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        return (await JsonAsync(resp)).GetProperty("project_id").GetString()!;
    }

    // ── Create, list, visibility ──────────────────────────────────────────

    [Fact]
    public async Task Create_Private_MakesTheCreatorLead()
    {
        var team = await NewTeamAsync();

        var id = await CreateProjectAsync(team, team.Lead, "Billing", "private");

        var project = await JsonAsync(await Send(HttpMethod.Get, $"/v1/projects/{id}", team.Lead));
        Assert.Equal("Private", project.GetProperty("visibility").GetString());
        var members = (await JsonAsync(await Send(HttpMethod.Get, $"/v1/projects/{id}/members", team.Lead))).GetProperty("members").EnumerateArray().ToList();
        var lead = Assert.Single(members);
        Assert.Equal(team.Lead.Id, lead.GetProperty("user_id").GetString());
        Assert.Equal("Lead", lead.GetProperty("role").GetString());
    }

    [Fact]
    public async Task FoldersOnDisk_AreChangedByTheLeadOnly_AndChecked()
    {
        var team = await NewTeamAsync();
        var id = await CreateProjectAsync(team, team.Lead, "Site");
        var folder = Path.Combine(Path.GetTempPath(), "sovrant-site");
        Task<HttpResponseMessage> Put(Person by, params string[] folders) => Send(HttpMethod.Put, $"/v1/projects/{id}/config", by,
            Json(new Dictionary<string, string> { ["folders.on_disk"] = JsonSerializer.Serialize(folders) }));

        Assert.Equal(HttpStatusCode.Forbidden, (await Put(team.Member, folder)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Put(team.Lead, "/etc")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Put(team.Lead, folder)).StatusCode);

        var config = (await JsonAsync(await Send(HttpMethod.Get, $"/v1/projects/{id}/config", team.Member))).GetProperty("config");
        Assert.Equal(folder, config.GetProperty("folders.save_here").GetString());
    }

    [Fact]
    public async Task Create_InvalidVisibility_Is400()
    {
        var team = await NewTeamAsync();

        var resp = await Send(HttpMethod.Post, $"/v1/workspaces/{team.WorkspaceId}/projects", team.Lead,
            Json(new { name = "X", slug = "x-slug", visibility = "secret" }));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Equal("invalid_visibility", (await JsonAsync(resp)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task List_HidesPrivateProjects_FromPeopleWhoCantOpenThem()
    {
        var team = await NewTeamAsync();
        var open = await CreateProjectAsync(team, team.Lead, "Open");
        var secret = await CreateProjectAsync(team, team.Lead, "Secret", "private");

        Assert.Equal(new[] { open, secret }.Order().ToList(), await ListIdsAsync(team, team.Lead));
        Assert.Equal(new[] { open, secret }.Order().ToList(), await ListIdsAsync(team, team.Admin)); // workspace admin
        Assert.Equal([open], await ListIdsAsync(team, team.Member));
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Get, $"/v1/projects/{secret}", team.Member)).StatusCode);
    }

    [Fact]
    public async Task SetVisibility_OnlyTheLeadCan_AndAnAdminMustAppointOneWhenThereIsNone()
    {
        var team = await NewTeamAsync();
        var id = await CreateProjectAsync(team, team.Lead, "Q3 launch");

        var notLead = await Send(HttpMethod.Put, $"/v1/projects/{id}/visibility", team.Member, Json(new { visibility = "private" }));
        Assert.Equal(HttpStatusCode.Forbidden, notLead.StatusCode);
        Assert.Equal("not_lead", (await JsonAsync(notLead)).GetProperty("code").GetString());
        // a workspace admin is not special-cased
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Put, $"/v1/projects/{id}/visibility", team.Admin, Json(new { visibility = "private" }))).StatusCode);

        var ok = await Send(HttpMethod.Put, $"/v1/projects/{id}/visibility", team.Lead, Json(new { visibility = "private", keep_user_ids = new[] { team.Member.Id } }));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("Private", (await JsonAsync(ok)).GetProperty("visibility").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, $"/v1/projects/{id}", team.Member)).StatusCode); // kept
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Get, $"/v1/projects/{id}", team.Outsider)).StatusCode);
    }

    [Fact]
    public async Task SetVisibility_ProjectWithoutALead_Is409_UntilAnAdminAppointsOne()
    {
        var team = await NewTeamAsync();
        var projects = _factory.Services.GetRequiredService<IProjectService>();
        var legacy = await projects.CreateAsync(team.WorkspaceId, "Legacy", $"legacy-{Guid.NewGuid():N}"[..20]); // no creator: no Lead

        var none = await Send(HttpMethod.Put, $"/v1/projects/{legacy.ProjectId}/visibility", team.Lead, Json(new { visibility = "private" }));
        Assert.Equal(HttpStatusCode.Conflict, none.StatusCode);
        Assert.Equal("no_lead", (await JsonAsync(none)).GetProperty("code").GetString());

        // A plain member can't appoint a Lead; a workspace admin can.
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, $"/v1/projects/{legacy.ProjectId}/lead", team.Member, Json(new { user_id = team.Member.Id }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, $"/v1/projects/{legacy.ProjectId}/lead", team.Admin, Json(new { user_id = team.Lead.Id }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Put, $"/v1/projects/{legacy.ProjectId}/visibility", team.Lead, Json(new { visibility = "private" }))).StatusCode);

        // Someone outside the workspace can't be made Lead.
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(HttpMethod.Post, $"/v1/projects/{legacy.ProjectId}/lead", team.Admin, Json(new { user_id = team.Outsider.Id }))).StatusCode);
    }

    [Fact]
    public async Task PreviewVisibility_ListsWhoWouldLoseAccess_WithoutChangingAnything()
    {
        var team = await NewTeamAsync();
        var id = await CreateProjectAsync(team, team.Lead, "Q3 launch");

        var resp = await Send(HttpMethod.Post, $"/v1/projects/{id}/visibility/preview", team.Lead, Json(new { visibility = "private", keep_user_ids = Array.Empty<string>() }));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var lose = (await JsonAsync(resp)).GetProperty("loses_access").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal([team.Member.Id], lose); // the Lead stays, the workspace admin keeps access, the plain member would lose it
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, $"/v1/projects/{id}", team.Member)).StatusCode); // still Team
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, $"/v1/projects/{id}/visibility/preview", team.Member, Json(new { visibility = "private" }))).StatusCode);
    }

    [Fact]
    public async Task Members_TheLeadCanManageThem_APlainMemberCant()
    {
        var team = await NewTeamAsync();
        var id = await CreateProjectAsync(team, team.Lead, "Q3 launch");

        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, $"/v1/projects/{id}/members", team.Member, Json(new { user_id = team.Member.Id, role = "viewer" }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, $"/v1/projects/{id}/members", team.Lead, Json(new { user_id = team.Member.Id, role = "viewer" }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Delete, $"/v1/projects/{id}/members/{Uri.EscapeDataString(team.Member.Id)}", team.Lead)).StatusCode);
    }

    // ── Artifacts follow the project's visibility ─────────────────────────

    [Fact]
    public async Task Artifacts_OfAPrivateProject_AreOnlyForPeopleWhoCanOpenIt()
    {
        var team = await NewTeamAsync();
        var id = await CreateProjectAsync(team, team.Lead, "Secret", "private");

        var asMember = await Send(HttpMethod.Get, $"/v1/artifacts?workspace_id={team.WorkspaceId}&project_id={id}", team.Member);
        var asLead = await Send(HttpMethod.Get, $"/v1/artifacts?workspace_id={team.WorkspaceId}&project_id={id}", team.Lead);

        Assert.Equal(HttpStatusCode.Forbidden, asMember.StatusCode);
        Assert.Equal(HttpStatusCode.OK, asLead.StatusCode);
    }

    // ── Delete ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Delete_ReportsAndRemovesEverythingItWarnedAbout()
    {
        var team = await NewTeamAsync();
        var id = await CreateProjectAsync(team, team.Lead, "Q3 launch");
        var folderResp = await Send(HttpMethod.Post, "/v1/session-folders", team.Lead, Json(new { name = "Proposals", project_id = id }));
        Assert.Equal(HttpStatusCode.Created, folderResp.StatusCode);
        var folderId = (await JsonAsync(folderResp)).GetProperty("folder_id").GetString()!;
        var sessionId = await NewConversationAsync(team.Lead, isPrivate: false);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Put, $"/v1/sessions/{sessionId}/project", team.Lead, Json(new { project_id = id, folder_id = folderId }))).StatusCode);
        await WriteArtifactAsync(team.WorkspaceId, id, "notes.md");
        await WriteArtifactAsync(team.WorkspaceId, id, "plan.docx");

        var impact = await JsonAsync(await Send(HttpMethod.Get, $"/v1/projects/{id}/delete-impact", team.Lead));
        Assert.Equal(1, impact.GetProperty("impact").GetProperty("conversations").GetInt32());
        Assert.Equal(1, impact.GetProperty("impact").GetProperty("folders").GetInt32());
        Assert.Equal(2, impact.GetProperty("artifacts").GetInt32());
        Assert.Equal(1, impact.GetProperty("documents").GetInt32());

        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Delete, $"/v1/projects/{id}", team.Member)).StatusCode);
        var deleted = await Send(HttpMethod.Delete, $"/v1/projects/{id}", team.Lead);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(2, (await JsonAsync(deleted)).GetProperty("artifacts_deleted").GetInt32());

        Assert.Null(await _factory.Services.GetRequiredService<IProjectService>().GetAsync(id));
        var sessions = _factory.Services.GetRequiredService<ISessionStore>();
        Assert.Null(await sessions.GetProjectIdAsync(sessionId)); // the conversation survived, in "No project"
        var scope = new ArtifactScope { WorkspaceId = team.WorkspaceId, ProjectId = id };
        Assert.Empty(await ToListAsync(_factory.Services.GetRequiredService<IArtifactStore>().ListAsync(scope)));
    }

    // ── Project folders ───────────────────────────────────────────────────

    [Fact]
    public async Task Folders_CanBeCreatedInAProjectYouCanOpen_AndCarryItsId()
    {
        var team = await NewTeamAsync();
        var open = await CreateProjectAsync(team, team.Lead, "Open");
        var secret = await CreateProjectAsync(team, team.Lead, "Secret", "private");

        var created = await Send(HttpMethod.Post, "/v1/session-folders", team.Member, Json(new { name = "Research", project_id = open }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(open, (await JsonAsync(created)).GetProperty("project_id").GetString());

        var refused = await Send(HttpMethod.Post, "/v1/session-folders", team.Member, Json(new { name = "Research", project_id = secret }));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("no_access", (await JsonAsync(refused)).GetProperty("code").GetString());

        // The same name in "No project" (no project_id) is fine.
        Assert.Equal(HttpStatusCode.Created, (await Send(HttpMethod.Post, "/v1/session-folders", team.Member, Json(new { name = "Research" }))).StatusCode);
    }

    [Fact]
    public async Task Folders_ASubfolderCantBeCreatedInAnotherProjectThanItsParent()
    {
        var team = await NewTeamAsync();
        var a = await CreateProjectAsync(team, team.Lead, "Alpha");
        var b = await CreateProjectAsync(team, team.Lead, "Beta");
        var parent = (await JsonAsync(await Send(HttpMethod.Post, "/v1/session-folders", team.Lead, Json(new { name = "Top", project_id = a })))).GetProperty("folder_id").GetString();

        var resp = await Send(HttpMethod.Post, "/v1/session-folders", team.Lead, Json(new { name = "Child", parent_folder_id = parent, project_id = b }));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Equal("wrong_project", (await JsonAsync(resp)).GetProperty("code").GetString());
    }

    // ── Moving a conversation ─────────────────────────────────────────────

    [Fact]
    public async Task Move_WideningAccess_Is409UntilConfirmed()
    {
        var team = await NewTeamAsync();
        var billing = await CreateProjectAsync(team, team.Lead, "Billing", "private");
        var support = await CreateProjectAsync(team, team.Lead, "Support");
        var sessionId = await NewConversationAsync(team.Lead, isPrivate: false);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Put, $"/v1/sessions/{sessionId}/project", team.Lead, Json(new { project_id = billing }))).StatusCode);

        var impact = await JsonAsync(await Send(HttpMethod.Get, $"/v1/sessions/{sessionId}/move-impact?project_id={support}", team.Lead));
        Assert.True(impact.GetProperty("widens_access").GetBoolean());

        var refused = await Send(HttpMethod.Put, $"/v1/sessions/{sessionId}/project", team.Lead, Json(new { project_id = support }));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var body = await JsonAsync(refused);
        Assert.Equal("confirmation_required", body.GetProperty("code").GetString());
        Assert.True(body.GetProperty("impact").GetProperty("widens_access").GetBoolean());
        Assert.Equal(billing, await ProjectOfAsync(sessionId)); // nothing moved

        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Put, $"/v1/sessions/{sessionId}/project", team.Lead, Json(new { project_id = support, confirm_widening = true }))).StatusCode);
        Assert.Equal(support, await ProjectOfAsync(sessionId));
        Assert.False(await IsPrivateAsync(sessionId)); // its own flag was left alone
    }

    [Fact]
    public async Task Move_AndMakePrivate_NeedsNoConfirmation_AndSetsTheFlag()
    {
        var team = await NewTeamAsync();
        var billing = await CreateProjectAsync(team, team.Lead, "Billing", "private");
        var support = await CreateProjectAsync(team, team.Lead, "Support");
        var sessionId = await NewConversationAsync(team.Lead, isPrivate: false);
        await Send(HttpMethod.Put, $"/v1/sessions/{sessionId}/project", team.Lead, Json(new { project_id = billing }));

        var resp = await Send(HttpMethod.Put, $"/v1/sessions/{sessionId}/project", team.Lead, Json(new { project_id = support, make_private = true }));

        Assert.Equal(HttpStatusCode.NoContent, resp.StatusCode);
        Assert.True(await IsPrivateAsync(sessionId));
    }

    [Fact]
    public async Task Move_IntoAPrivateProjectYouCantOpen_Is403_AndSomeoneElsesConversationIs404()
    {
        var team = await NewTeamAsync();
        var secret = await CreateProjectAsync(team, team.Lead, "Secret", "private");
        var mine = await NewConversationAsync(team.Member, isPrivate: true);

        var noAccess = await Send(HttpMethod.Put, $"/v1/sessions/{mine}/project", team.Member, Json(new { project_id = secret }));
        Assert.Equal(HttpStatusCode.Forbidden, noAccess.StatusCode);
        Assert.Equal("no_access", (await JsonAsync(noAccess)).GetProperty("code").GetString());

        var theirs = await Send(HttpMethod.Put, $"/v1/sessions/{mine}/project", team.Lead, Json(new { project_id = (string?)null }));
        Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
    }

    // ── helpers ───────────────────────────────────────────────────────────

    private async Task<List<string>> ListIdsAsync(Team team, Person by)
    {
        var resp = await Send(HttpMethod.Get, $"/v1/workspaces/{team.WorkspaceId}/projects", by);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return (await JsonAsync(resp)).GetProperty("projects").EnumerateArray().Select(p => p.GetProperty("project_id").GetString()!).Order().ToList();
    }

    private async Task<string> NewConversationAsync(Person owner, bool isPrivate)
    {
        var id = $"s149-{Guid.NewGuid():N}";
        var sessions = _factory.Services.GetRequiredService<ISessionStore>();
        await sessions.AppendAsync(id, new SessionEntry(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, "user", "hi"), owner.Id);
        await sessions.UpdatePrivacyAsync(id, owner.Id, isPrivate);
        return id;
    }

    private Task<string?> ProjectOfAsync(string sessionId) =>
        _factory.Services.GetRequiredService<ISessionStore>().GetProjectIdAsync(sessionId);

    private async Task<bool> IsPrivateAsync(string sessionId) =>
        await _factory.Services.GetRequiredService<ISessionStore>().GetIsPrivateAsync(sessionId) ?? true;

    private async Task WriteArtifactAsync(string workspaceId, string projectId, string file)
    {
        var store = _factory.Services.GetRequiredService<IArtifactStore>();
        var handle = await store.CreateRunScopeAsync(new ArtifactScope { WorkspaceId = workspaceId, ProjectId = projectId, RunId = $"run-{Guid.NewGuid():N}" });
        await store.WriteAsync(handle, file, new MemoryStream("x"u8.ToArray()));
    }

    private static async Task<List<T>> ToListAsync<T>(IAsyncEnumerable<T> source)
    {
        var list = new List<T>();
        await foreach (var item in source)
            list.Add(item);
        return list;
    }

    private static JsonContent Json(object body) => JsonContent.Create(body);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage resp)
    {
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, Person by, HttpContent? body = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", by.Token);
        if (body is not null) req.Content = body;
        return _client.SendAsync(req);
    }
}
