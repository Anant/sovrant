using System.Text.Json.Serialization;
using Sovrant.Runtime.Providers;

namespace Sovrant.Client.Remote;

/// <summary><see cref="IPersonModels"/> backed by the server's <c>/v1/users/me/models</c>. The server knows who is asking.</summary>
internal sealed class RemotePersonModels(ServerApi api) : IPersonModels
{
    private static string Route(string name, string? workspaceId) =>
        string.IsNullOrEmpty(workspaceId) ? "/v1/users/me/" + name : "/v1/users/me/" + name + ServerApi.Path($"?workspace_id={workspaceId}");

    public async Task<IReadOnlyList<ProviderModels>> ListAsync(string userId, string? workspaceId, CancellationToken ct = default) =>
        await api.GetAsync<List<ProviderModels>>(Route("models", workspaceId), "providers", ct) ?? [];

    public async Task<ModelPick?> GetAsync(string userId, string? workspaceId, CancellationToken ct = default) =>
        await api.GetAsync<Picked>(Route("model", workspaceId), ct: ct) is { ProviderId: { Length: > 0 } provider, Model: { Length: > 0 } model }
            ? new ModelPick(provider, model)
            : null;

    public async Task<string?> SetAsync(string userId, string? workspaceId, string providerId, string model, CancellationToken ct = default)
    {
        using var response = await api.SendAsync(HttpMethod.Put, Route("model", workspaceId), new { provider_id = providerId, model }, ct);
        if (ServerApi.IsRefusal(response))
            return (await ServerApi.ReadRefusalAsync(response, ct)).Message;
        response.EnsureSuccessStatusCode();
        return null;
    }

    private sealed record Picked(
        [property: JsonPropertyName("provider_id")] string? ProviderId,
        [property: JsonPropertyName("model")] string? Model);
}
