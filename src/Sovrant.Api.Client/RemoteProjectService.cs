using Microsoft.Data.Sqlite;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Client.Remote;

/// <summary>
/// <see cref="IProjectService"/> over the server's project endpoints. The server acts for the signed-in person,
/// so the user ids of the caller are not sent, and what they may not see is reported as missing.
/// </summary>
internal sealed class RemoteProjectService(ServerApi api) : IProjectService
{
    private static string Project(string id) => ServerApi.Path($"/v1/projects/{id}");

    public async Task<Project> CreateAsync(string workspaceId, string name, string slug, string? description = null,
        string? creatorUserId = null, ProjectVisibility visibility = ProjectVisibility.Team, CancellationToken ct = default)
    {
        using var response = await api.SendAsync(HttpMethod.Post, ServerApi.Path($"/v1/workspaces/{workspaceId}/projects"),
            new { name, slug, description, visibility = visibility.ToString() }, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            throw new SqliteException("A project with that slug already exists in this workspace.", 19); // As the local service reports it.
        if (ServerApi.IsRefusal(response))
            throw new InvalidOperationException((await ServerApi.ReadRefusalAsync(response, ct)).Message);
        response.EnsureSuccessStatusCode();
        return (await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<Project>(response.Content, ct))!;
    }

    public Task<IReadOnlyList<Project>> ListVisibleAsync(string workspaceId, string userId, bool includeArchived = false, CancellationToken ct = default) =>
        ListAsync(workspaceId, includeArchived, ct);

    public async Task<IReadOnlyList<Project>> ListAsync(string workspaceId, bool includeArchived = false, CancellationToken ct = default) =>
        await api.GetAsync<List<Project>>(ServerApi.Path($"/v1/workspaces/{workspaceId}/projects?includeArchived={includeArchived}"), "projects", ct) ?? [];

    public Task<ProjectDeleteImpact?> GetDeleteImpactAsync(string projectId, string? viewerUserId = null, CancellationToken ct = default) =>
        api.GetAsync<ProjectDeleteImpact>(Project(projectId) + "/delete-impact", "impact", ct);

    public Task<Project?> GetAsync(string projectId, CancellationToken ct = default) => api.GetAsync<Project>(Project(projectId), ct: ct);

    public Task<Project?> UpdateAsync(string projectId, string? name = null, string? slug = null, string? description = null, CancellationToken ct = default) =>
        api.TryAsync<Project>(HttpMethod.Put, Project(projectId), new { name, slug, description }, ct);

    public Task<bool> ArchiveAsync(string projectId, CancellationToken ct = default) =>
        api.TryAsync(HttpMethod.Post, Project(projectId) + "/archive", ct: ct);

    public Task<bool> UnarchiveAsync(string projectId, CancellationToken ct = default) =>
        api.TryAsync(HttpMethod.Post, Project(projectId) + "/unarchive", ct: ct);

    public Task<bool> DeleteAsync(string projectId, CancellationToken ct = default) =>
        api.TryAsync(HttpMethod.Delete, Project(projectId), ct: ct);

    public async Task<Project> SetVisibilityAsync(
        string projectId, string actingUserId, ProjectVisibility visibility, IReadOnlyCollection<string>? keepUserIds = null, CancellationToken ct = default)
    {
        using var response = await api.SendAsync(HttpMethod.Put, Project(projectId) + "/visibility",
            new { visibility = visibility.ToString(), keep_user_ids = keepUserIds }, ct);
        if (ServerApi.IsRefusal(response))
        {
            throw new ProjectException((await ServerApi.ReadRefusalAsync(response, ct)).Code switch
            {
                "not_lead" => ProjectError.NotLead,
                "no_lead" => ProjectError.NoLead,
                "not_found" => ProjectError.NotFound,
                _ => ProjectError.NoAccess,
            });
        }

        response.EnsureSuccessStatusCode();
        return (await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<Project>(response.Content, ct))!;
    }

    public Task<bool> AppointLeadAsync(string projectId, string userId, CancellationToken ct = default) =>
        api.TryAsync(HttpMethod.Post, Project(projectId) + "/lead", new { user_id = userId }, ct);

    public async Task<IReadOnlyList<ProjectMember>> ListMembersAsync(string projectId, CancellationToken ct = default) =>
        await api.GetAsync<List<ProjectMember>>(Project(projectId) + "/members", "members", ct) ?? [];

    public Task<bool> AddMemberAsync(string projectId, string userId, ProjectRole role, CancellationToken ct = default) =>
        api.TryAsync(HttpMethod.Post, Project(projectId) + "/members", new { user_id = userId, role = role.ToString() }, ct);

    public Task<bool> RemoveMemberAsync(string projectId, string userId, CancellationToken ct = default) =>
        api.TryAsync(HttpMethod.Delete, Project(projectId) + ServerApi.Path($"/members/{userId}"), ct: ct);

    /// <summary>The server answers a project only to people who can open it.</summary>
    public async Task<bool> HasAccessAsync(string projectId, string userId, CancellationToken ct = default) => await GetAsync(projectId, ct) is not null;

    public async Task<IReadOnlyDictionary<string, string>> GetConfigAsync(string projectId, CancellationToken ct = default) =>
        await api.GetAsync<Dictionary<string, string>>(Project(projectId) + "/config", "config", ct) ?? [];

    public async Task<IReadOnlyDictionary<string, string>> GetResolvedConfigAsync(string projectId, CancellationToken ct = default) =>
        await api.GetAsync<Dictionary<string, string>>(Project(projectId) + "/config?resolved=true", "config", ct) ?? [];

    public async Task SetConfigAsync(string projectId, IReadOnlyDictionary<string, string> values, CancellationToken ct = default)
    {
        using var response = await api.SendAsync(HttpMethod.Put, Project(projectId) + "/config", values, ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<IReadOnlyList<string>> ListSessionsAsync(string projectId, CancellationToken ct = default) =>
        await api.GetAsync<List<string>>(Project(projectId) + "/sessions", "sessions", ct) ?? [];

    public async Task<ProjectUsage> GetUsageAsync(string projectId, CancellationToken ct = default) =>
        await api.GetAsync<ProjectUsage>(Project(projectId) + "/usage", ct: ct) ?? new();

    public async Task<IReadOnlyList<WorkspaceMemoryEntry>> GetMemoryAsync(string projectId, string? layer = null, string? viewerUserId = null, CancellationToken ct = default) =>
        await api.GetAsync<List<WorkspaceMemoryEntry>>(Project(projectId) + (layer is null ? "/memory" : ServerApi.Path($"/memory?layer={layer}")), "memory", ct) ?? [];
}
