using System.Runtime.CompilerServices;
using System.Text.Json;
using Sovrant.Runtime.Artifacts;

namespace Sovrant.Client.Remote;

/// <summary>
/// <see cref="IArtifactStore"/> backed by the Sovrant server <c>/v1/artifacts</c> endpoints.
/// </summary>
public sealed class RemoteArtifactStore : IArtifactStore
{
    private readonly HttpClient _http;

    public RemoteArtifactStore(IHttpClientFactory httpClientFactory)
    {
        _http = httpClientFactory.CreateClient("SovrantApi");
    }

    public Task<ArtifactHandle> CreateRunScopeAsync(ArtifactScope scope, CancellationToken ct = default)
    {
        // In remote mode, the server creates run scopes during agent execution.
        return Task.FromResult(new ArtifactHandle { Scope = scope });
    }

    public Task WriteAsync(ArtifactHandle handle, string relativePath, Stream content, string? contentType = null, CancellationToken ct = default)
    {
        // Writing artifacts happens server-side during agent runs.
        return Task.CompletedTask;
    }

    public async Task<Stream> ReadAsync(ArtifactHandle handle, string relativePath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(relativePath);
        var runId = handle.Scope.RunId ?? "unknown";
        var response = await _http.GetAsync(
            new Uri($"/v1/artifacts/{Uri.EscapeDataString(runId)}/{Escape(relativePath)}{Query(handle.Scope)}", UriKind.Relative),
            HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStreamAsync(ct);
    }

    /// <summary>A run's files as one .zip, or null when there are none to read.</summary>
    public async Task<Stream?> ZipAsync(ArtifactScope scope, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var response = await _http.GetAsync(
            new Uri($"/v1/artifacts/{Uri.EscapeDataString(scope.RunId ?? "unknown")}.zip{Query(scope)}", UriKind.Relative),
            HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            return null;
        }

        return await response.Content.ReadAsStreamAsync(ct);
    }

    public async IAsyncEnumerable<ArtifactEntry> ListAsync(ArtifactScope scope, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var run = scope.RunId is null ? string.Empty : $"&run_id={Uri.EscapeDataString(scope.RunId)}";
        using var response = await _http.GetAsync(new Uri($"/v1/artifacts{Query(scope)}{run}", UriKind.Relative), ct);
        if (!response.IsSuccessStatusCode)
            yield break;

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(json);

        if (doc.RootElement.TryGetProperty("artifacts", out var arr))
        {
            foreach (var item in arr.EnumerateArray())
            {
                var path = item.TryGetProperty("relative_path", out var p) ? p.GetString() ?? string.Empty : string.Empty;
                var size = item.TryGetProperty("size_bytes", out var s) ? s.GetInt64() : 0;
                var contentType = item.TryGetProperty("content_type", out var c) ? c.GetString() : null;
                var runId = item.TryGetProperty("run_id", out var r) ? r.GetString() : null;
                var lastModified = item.TryGetProperty("last_modified", out var lm) && lm.TryGetDateTimeOffset(out var dt)
                    ? dt : DateTimeOffset.UtcNow;

                yield return new ArtifactEntry
                {
                    RelativePath = path,
                    SizeBytes = size,
                    ContentType = contentType,
                    RunId = runId,
                    LastModified = lastModified,
                };
            }
        }
    }

    // The server finds the folder from the ids, however it was named.
    private static string Query(ArtifactScope scope) =>
        $"?workspace_id={Uri.EscapeDataString(scope.WorkspaceId)}&project_id={Uri.EscapeDataString(scope.ProjectId)}";

    private static string Escape(string relativePath) =>
        string.Join('/', relativePath.Split('/', '\\').Select(Uri.EscapeDataString));

    public Task SetCodeMetadataAsync(ArtifactHandle handle, CodeManifest metadata, CancellationToken ct = default)
    {
        // Manifest is managed server-side during agent execution; no client update needed.
        return Task.CompletedTask;
    }

    public async Task DeleteAsync(ArtifactScope scope, CancellationToken ct = default)
    {
        if (scope.RunId is not null)
        {
            await _http.DeleteAsync(new Uri($"/v1/artifacts/{Uri.EscapeDataString(scope.RunId)}{Query(scope)}", UriKind.Relative), ct);
        }
    }

    public Task<Uri?> GetAccessUrlAsync(ArtifactHandle handle, string relativePath, TimeSpan ttl, CancellationToken ct = default)
    {
        var runId = handle.Scope.RunId ?? "unknown";
        var baseUrl = _http.BaseAddress?.ToString().TrimEnd('/') ?? string.Empty;
        var url = $"{baseUrl}/v1/artifacts/{Uri.EscapeDataString(runId)}/{Escape(relativePath)}{Query(handle.Scope)}";
        return Task.FromResult<Uri?>(new Uri(url));
    }
}
