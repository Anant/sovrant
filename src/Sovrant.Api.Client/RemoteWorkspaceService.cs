using System.Collections.Concurrent;
using System.Net.Http.Json;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Client.Remote;

/// <summary><see cref="IWorkspaceService"/> over the server's workspace endpoints, for the signed-in person.</summary>
internal sealed class RemoteWorkspaceService(ServerApi api) : IWorkspaceService
{
    private static string Workspace(string id) => ServerApi.Path($"/v1/workspaces/{id}");

    // Deleting needs the workspace an entry is in, which the callers don't carry, so listing remembers it.
    private readonly ConcurrentDictionary<string, string> _memoryWorkspaces = new(StringComparer.Ordinal);

    // The server makes the personal workspace with the account.
    public async Task<Workspace> CreatePersonalWorkspaceAsync(string userId, CancellationToken ct = default) =>
        await GetPersonalAsync(userId, ct) ?? throw ServerApi.OnServerOnly();

    public async Task<Workspace> CreateTeamWorkspaceAsync(string name, string slug, string ownerId, CancellationToken ct = default)
    {
        using var response = await api.SendAsync(HttpMethod.Post, "/v1/workspaces", new { name, slug }, ct);
        if (ServerApi.IsRefusal(response))
            throw new InvalidOperationException((await ServerApi.ReadRefusalAsync(response, ct)).Message);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Workspace>(ct))!;
    }

    public Task<Workspace?> GetAsync(string workspaceId, CancellationToken ct = default) => api.GetAsync<Workspace>(Workspace(workspaceId), ct: ct);

    public async Task<Workspace?> GetPersonalAsync(string userId, CancellationToken ct = default) =>
        (await ListForUserAsync(userId, ct)).FirstOrDefault(w => w.Type == WorkspaceType.Personal);

    public async Task<IReadOnlyList<Workspace>> ListForUserAsync(string userId, CancellationToken ct = default) =>
        await api.GetAsync<List<Workspace>>("/v1/workspaces", "workspaces", ct) ?? [];

    // The server answers this for an admin only.
    public async Task<IReadOnlyList<Workspace>> ListAllAsync(CancellationToken ct = default) =>
        await api.GetAsync<List<Workspace>>("/v1/workspaces?all=true", "workspaces", ct) ?? [];

    public Task<Workspace?> UpdateAsync(string workspaceId, string? name, string? slug, CancellationToken ct = default) =>
        api.TryAsync<Workspace>(HttpMethod.Put, Workspace(workspaceId), new { name, slug }, ct);

    public Task<bool> DeleteAsync(string workspaceId, CancellationToken ct = default) =>
        api.TryAsync(HttpMethod.Delete, Workspace(workspaceId), ct: ct);

    public async Task<bool> IsMemberAsync(string workspaceId, string userId, CancellationToken ct = default) =>
        await GetMemberRoleAsync(workspaceId, userId, ct) is not null;

    public async Task<WorkspaceRole?> GetMemberRoleAsync(string workspaceId, string userId, CancellationToken ct = default) =>
        (await ListMembersAsync(workspaceId, ct)).FirstOrDefault(m => m.UserId == userId)?.Role;

    public async Task<IReadOnlyList<WorkspaceMember>> ListMembersAsync(string workspaceId, CancellationToken ct = default) =>
        await api.GetAsync<List<WorkspaceMember>>(Workspace(workspaceId) + "/members", "members", ct) ?? [];

    public async Task AddMemberAsync(string workspaceId, string userId, WorkspaceRole role, CancellationToken ct = default)
    {
        using var response = await api.SendAsync(HttpMethod.Post, Workspace(workspaceId) + "/members", new { user_id = userId, role = role.ToString() }, ct);
        response.EnsureSuccessStatusCode();
    }

    public Task<bool> RemoveMemberAsync(string workspaceId, string userId, CancellationToken ct = default) =>
        api.TryAsync(HttpMethod.Delete, Workspace(workspaceId) + ServerApi.Path($"/members/{userId}"), ct: ct);

    public async Task<IReadOnlyDictionary<string, string>> GetConfigAsync(string workspaceId, CancellationToken ct = default) =>
        await api.GetAsync<Dictionary<string, string>>(Workspace(workspaceId) + "/config", "config", ct) ?? [];

    public async Task SetConfigAsync(string workspaceId, IReadOnlyDictionary<string, string> values, CancellationToken ct = default)
    {
        using var response = await api.SendAsync(HttpMethod.Put, Workspace(workspaceId) + "/config", values, ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task<WorkspaceUsage> GetUsageAsync(string workspaceId, CancellationToken ct = default) =>
        await api.GetAsync<WorkspaceUsage>(Workspace(workspaceId) + "/usage", ct: ct) ?? new();

    public async Task<IReadOnlyList<WorkspaceMemoryEntry>> ListMemoryAsync(string workspaceId, string? layer = null, string? viewerUserId = null, CancellationToken ct = default)
    {
        var entries = await api.GetAsync<List<WorkspaceMemoryEntry>>(
            Workspace(workspaceId) + (layer is null ? "/memory" : ServerApi.Path($"/memory?layer={layer}")), "memory", ct) ?? [];
        foreach (var entry in entries)
            _memoryWorkspaces[entry.MemoryId] = entry.WorkspaceId;
        return entries;
    }

    public async Task SaveMemoryAsync(WorkspaceMemoryEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using var response = await api.SendAsync(HttpMethod.Post, Workspace(entry.WorkspaceId) + "/memory",
            new { memory_id = entry.MemoryId, layer = entry.Layer, content = entry.Content, confidence = entry.Confidence, project_id = entry.ProjectId, is_private = entry.IsPrivate }, ct);
        response.EnsureSuccessStatusCode();
    }

    public Task<bool> DeleteMemoryAsync(string memoryId, CancellationToken ct = default) =>
        _memoryWorkspaces.TryGetValue(memoryId, out var workspaceId)
            ? api.TryAsync(HttpMethod.Delete, Workspace(workspaceId) + ServerApi.Path($"/memory/{memoryId}"), ct: ct)
            : Task.FromResult(false);

    // These need more than the calls carry. Only the server's own admin screens use them.
    public Task<WorkspaceInvite> CreateInviteAsync(string workspaceId, string email, WorkspaceRole role, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<bool> AcceptInviteAsync(string token, string userId, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<bool> DeleteInviteAsync(string inviteId, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<IReadOnlyList<WorkspaceInvite>> ListInvitesAsync(string workspaceId, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
}
