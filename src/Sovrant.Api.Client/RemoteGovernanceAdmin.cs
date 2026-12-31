using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Sovrant.Runtime.Governance;

namespace Sovrant.Client.Remote;

/// <summary><see cref="IGovernanceAdmin"/> backed by the Sovrant server's <c>/v1/governance</c>.</summary>
public sealed class RemoteGovernanceAdmin(IHttpClientFactory httpClientFactory) : IGovernanceAdmin
{
    private static readonly Uri Route = new("/v1/governance", UriKind.Relative);

    public async Task<GovernanceSettings> GetAsync(CancellationToken ct = default)
    {
        using var http = httpClientFactory.CreateClient("SovrantApi");
        return await http.GetFromJsonAsync<GovernanceSettings>(Route, Json, ct).ConfigureAwait(false)
            ?? throw new HttpRequestException("The server sent no settings.");
    }

    public async Task<string?> SaveAsync(GovernanceChanges changes, CancellationToken ct = default)
    {
        using var http = httpClientFactory.CreateClient("SovrantApi");
        using var response = await http.PatchAsJsonAsync(Route, changes, Json, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false);
            return body.TryGetProperty("error", out var error) ? error.GetString() : "The server refused this.";
        }

        response.EnsureSuccessStatusCode();
        return null;
    }

    public Task<CommandTestResult> TestCommandAsync(string command, CancellationToken ct = default) =>
        PostAsync<CommandTestResult>("/v1/governance/test-command", new { command }, ct);

    public Task<FolderCheck> TestPathAsync(string path, CancellationToken ct = default) =>
        PostAsync<FolderCheck>("/v1/governance/test-path", new { path }, ct);

    private static JsonSerializerOptions Json => JsonSerializerOptions.Web;

    private async Task<T> PostAsync<T>(string route, object body, CancellationToken ct)
    {
        using var http = httpClientFactory.CreateClient("SovrantApi");
        using var response = await http.PostAsJsonAsync(new Uri(route, UriKind.Relative), body, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false)
            ?? throw new HttpRequestException("The server sent no answer.");
    }
}
