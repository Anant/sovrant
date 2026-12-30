using System.Text.Json.Serialization;
using Sovrant.Api.Config;
using Sovrant.Runtime.Preferences;

namespace Sovrant.Client.Remote;

/// <summary><see cref="IServerPreferences"/> backed by the server's <c>/v1/users/me/preferences</c>.</summary>
internal sealed class RemoteServerPreferences(ServerApi api, IUserPreferenceStore local) : IServerPreferences
{
    private const string Route = "/v1/users/me/preferences";

    private static string? Name(string key) => SharedPreferences.Keys.FirstOrDefault(p => p.Value == key).Key;

    public async Task<string?> GetAsync(string userId, string key, CancellationToken ct = default) =>
        Name(key) is { } name
            ? (await ReadAsync(ct)).Preferences?.GetValueOrDefault(name)
            : await local.GetAsync(userId, key, ct);

    public Task SetAsync(string userId, string key, string value, CancellationToken ct = default) =>
        Name(key) is { } name ? PatchAsync(name, value, ct) : local.SetAsync(userId, key, value, ct);

    public Task DeleteAsync(string userId, string key, CancellationToken ct = default) =>
        Name(key) is { } name ? PatchAsync(name, null, ct) : local.DeleteAsync(userId, key, ct);

    public async Task<IReadOnlyDictionary<string, string>> GetAllAsync(string userId, CancellationToken ct = default)
    {
        var all = new Dictionary<string, string>(await local.GetAllAsync(userId, ct), StringComparer.Ordinal);
        var server = (await ReadAsync(ct)).Preferences;
        foreach (var (name, key) in SharedPreferences.Keys)
        {
            all.Remove(key);
            if (server?.GetValueOrDefault(name) is { } value)
                all[key] = value;
        }

        return all;
    }

    public async Task<(int? MaxTokens, WebSearchBackend? WebSearch)> GetAdminSetAsync(CancellationToken ct = default)
    {
        var answer = await ReadAsync(ct);
        return (answer.AdminMaxTokens,
            Enum.TryParse<WebSearchBackend>(answer.AdminWebSearch, ignoreCase: true, out var search) ? search : null);
    }

    private async Task<Answer> ReadAsync(CancellationToken ct) => await api.GetAsync<Answer>(Route, ct: ct) ?? new(null, null, null);

    private async Task PatchAsync(string name, string? value, CancellationToken ct)
    {
        using var response = await api.SendAsync(HttpMethod.Patch, Route, new Dictionary<string, string?> { [name] = value }, ct);
        if (ServerApi.IsRefusal(response))
            throw new InvalidOperationException((await ServerApi.ReadRefusalAsync(response, ct)).Message);
        response.EnsureSuccessStatusCode();
    }

    private sealed record Answer(
        [property: JsonPropertyName("preferences")] Dictionary<string, string>? Preferences,
        [property: JsonPropertyName("admin_max_tokens")] int? AdminMaxTokens,
        [property: JsonPropertyName("admin_web_search")] string? AdminWebSearch);
}
