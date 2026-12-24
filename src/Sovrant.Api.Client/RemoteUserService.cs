using Sovrant.Runtime.Users;

namespace Sovrant.Client.Remote;

/// <summary>Looks up people on the server. Accounts are managed in the server's own Admin screens.</summary>
internal sealed class RemoteUserService(ServerApi api) : IUserService
{
    /// <summary>The person themselves, or anyone for an admin. Null for others: the server does not say.</summary>
    public Task<User?> GetAsync(string userId, CancellationToken ct = default) => api.GetAsync<User>(ServerApi.Path($"/v1/users/{userId}"), ct: ct);

    public Task<UserProfile?> GetProfileAsync(string userId, CancellationToken ct = default) =>
        api.GetAsync<UserProfile>(ServerApi.Path($"/v1/users/{userId}"), ct: ct);

    public Task<User?> GetByEmailAsync(string email, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<User> CreateAsync(string? email = null, string role = "user", string? team = null, string? userId = null, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<IReadOnlyList<User>> ListAsync(UserListFilter? filter = null, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<int> CountAsync(UserListFilter? filter = null, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<User?> UpdateAsync(string userId, string? email = null, string? role = null, string? team = null, string? status = null, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<bool> DeactivateAsync(string userId, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<bool> ReactivateAsync(string userId, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<bool> HardDeleteAsync(string userId, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<IReadOnlyList<string>> ListSessionsAsync(string userId, int limit = 100, int offset = 0, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<UserUsage> GetUsageAsync(string userId, string? model = null, DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
    public Task<IReadOnlyList<UserAuditEvent>> ListAuditEventsAsync(string userId, int limit = 100, CancellationToken ct = default) => throw ServerApi.OnServerOnly();
}
