using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Sovrant.Runtime.Folders;

namespace Sovrant.Client.Remote;

/// <summary><see cref="IProjectFiles"/> backed by the Sovrant server's <c>/v1/projects/{id}/files</c> endpoints.</summary>
public sealed class RemoteProjectFiles(IHttpClientFactory httpClientFactory) : IProjectFiles
{
    public async Task<ProjectFileListing?> ListAsync(string projectId, string? folder, string? path, CancellationToken ct = default)
    {
        using var response = await SendAsync(projectId, string.Empty, folder, path, ct).ConfigureAwait(false);
        return response.StatusCode == HttpStatusCode.NotFound
            ? null
            : await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<ProjectFileListing>(ct).ConfigureAwait(false);
    }

    public Task<Stream?> OpenAsync(string projectId, string folder, string path, CancellationToken ct = default) =>
        DownloadAsync(projectId, "/content", folder, path, ct);

    public Task<Stream?> ZipAsync(string projectId, string folder, string? path, CancellationToken ct = default) =>
        DownloadAsync(projectId, "/zip", folder, path, ct);

    private async Task<Stream?> DownloadAsync(string projectId, string route, string folder, string? path, CancellationToken ct)
    {
        var response = await SendAsync(projectId, route, folder, path, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            response.Dispose();
            return null;
        }

        if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge)
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false);
            response.Dispose();
            throw new ProjectFileException(body.GetProperty("error").GetString() ?? "This folder is too large to download.");
        }

        return await response.EnsureSuccessStatusCode().Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(string projectId, string route, string? folder, string? path, CancellationToken ct)
    {
        using var http = httpClientFactory.CreateClient("SovrantApi");
        var url = $"/v1/projects/{Uri.EscapeDataString(projectId)}/files{route}" +
            $"?folder={Uri.EscapeDataString(folder ?? string.Empty)}&path={Uri.EscapeDataString(path ?? string.Empty)}";
        return await http.GetAsync(new Uri(url, UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
    }
}
