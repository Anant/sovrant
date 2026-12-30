using System.Net;
using System.Net.Http.Json;
using Sovrant.Runtime.Providers;

namespace Sovrant.Client.Remote;

/// <summary><see cref="IProviderAdmin"/> backed by the Sovrant server's <c>/v1/providers</c>. No key is kept here.</summary>
internal sealed class RemoteProviderAdmin(ServerApi api) : IProviderAdmin
{
    private const string Route = "/v1/providers";

    private static string One(string id) => ServerApi.Path($"/v1/providers/{id}");

    private static string Allowed(string? workspaceId) =>
        workspaceId is null ? Route + "/default-set" : ServerApi.Path($"/v1/workspaces/{workspaceId}/providers");

    public async Task<IReadOnlyList<ProviderInfo>> ListAsync(CancellationToken ct = default) =>
        await api.GetAsync<List<ProviderInfo>>(Route, "providers", ct) ?? [];

    // The server makes the signed-in person the owner.
    public Task<ProviderAdminResult> AddAsync(string userId, ProviderDraft draft, CancellationToken ct = default) =>
        SaveAsync(HttpMethod.Post, Route, draft, ct);

    public Task<ProviderAdminResult> UpdateAsync(string id, ProviderChange change, CancellationToken ct = default) =>
        SaveAsync(HttpMethod.Put, One(id), change, ct);

    public Task<bool> DeleteAsync(string id, CancellationToken ct = default) => api.TryAsync(HttpMethod.Delete, One(id), ct: ct);

    public async Task<ProviderTestResult> TestAsync(string id, string? baseUrl = null, string? apiKey = null, CancellationToken ct = default) =>
        await api.TryAsync<ProviderTestResult>(HttpMethod.Post, One(id) + "/test", new { base_url = baseUrl, api_key = apiKey }, ct)
            ?? new ProviderTestResult(false, "The server refused this.");

    public async Task<IReadOnlyList<string>> ListModelsAsync(string id, CancellationToken ct = default) =>
        await api.GetAsync<List<string>>(One(id) + "/models", "models", ct) ?? [];

    public async Task<IReadOnlyList<string>> GetAllowedAsync(string? workspaceId, CancellationToken ct = default) =>
        await api.GetAsync<List<string>>(Allowed(workspaceId), "provider_ids", ct) ?? [];

    public async Task<string?> SetAllowedAsync(string? workspaceId, IReadOnlyList<string> providerIds, CancellationToken ct = default)
    {
        using var response = await api.SendAsync(HttpMethod.Put, Allowed(workspaceId), new { provider_ids = providerIds }, ct);
        if (ServerApi.IsRefusal(response))
            return (await ServerApi.ReadRefusalAsync(response, ct)).Message;
        response.EnsureSuccessStatusCode();
        return null;
    }

    private async Task<ProviderAdminResult> SaveAsync(HttpMethod method, string path, object body, CancellationToken ct)
    {
        using var response = await api.SendAsync(method, path, body, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return ProviderAdminResult.Missing;
        if (ServerApi.IsRefusal(response))
            return ProviderAdminResult.Fail((await ServerApi.ReadRefusalAsync(response, ct)).Message);
        response.EnsureSuccessStatusCode();
        return new(await response.Content.ReadFromJsonAsync<ProviderInfo>(ct), null);
    }
}
