using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Sovrant.Runtime.Folders;

namespace Sovrant.Client.Remote;

/// <summary><see cref="ICodeFolderAdmin"/> backed by the Sovrant server's <c>/v1/governance/code-folders</c>.</summary>
public sealed class RemoteCodeFolderAdmin(IHttpClientFactory httpClientFactory) : ICodeFolderAdmin
{
    private static readonly Uri Route = new("/v1/governance/code-folders", UriKind.Relative);

    public async Task<CodeFolderSettings> GetAsync(CancellationToken ct = default)
    {
        using var http = httpClientFactory.CreateClient("SovrantApi");
        return await http.GetFromJsonAsync<CodeFolderSettings>(Route, ct).ConfigureAwait(false)
            ?? throw new HttpRequestException("The server sent no code folders.");
    }

    public async Task<string?> SaveAsync(IReadOnlyList<string> folders, CodeFolderUse use, CancellationToken ct = default)
    {
        using var http = httpClientFactory.CreateClient("SovrantApi");
        using var response = await http.PutAsJsonAsync(Route, new { folders, use }, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false);
            return body.TryGetProperty("error", out var error) ? error.GetString() : "The server refused this.";
        }

        response.EnsureSuccessStatusCode();
        return null;
    }
}
