using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Sovrant.Runtime.ChatFiles;

namespace Sovrant.Client.Remote;

/// <summary>The files attached to chats, kept by the server (Phase 146 step 2).</summary>
internal sealed class RemoteChatFiles(ServerApi server, IHttpClientFactory httpClientFactory) : IChatFiles
{
    private readonly HttpClient _http = httpClientFactory.CreateClient("SovrantApi");

    /// <summary>The server's own limit may be lower; it says so when it refuses a file.</summary>
    public long MaxFileBytes => ChatFileLimits.MaxBytes;

    public async Task<ChatFile> AddAsync(string sessionId, string name, Stream content, string? userId, CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent();
        using var file = new StreamContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", string.IsNullOrWhiteSpace(name) ? "file" : name);
        using var response = await _http.PostAsync(Files(sessionId), form, ct);
        if (response.StatusCode is HttpStatusCode.RequestEntityTooLarge)
            throw new ChatFileException($"'{name}' is larger than the server allows.");
        if (ServerApi.IsRefusal(response))
            throw new ChatFileException((await ServerApi.ReadRefusalAsync(response, ct)).Message);
        response.EnsureSuccessStatusCode();
        return Read(JsonElement.Parse(await response.Content.ReadAsStringAsync(ct)));
    }

    public async Task<IReadOnlyList<ChatFile>> ListAsync(string sessionId, CancellationToken ct = default) =>
        await server.GetAsync<JsonElement?>(Files(sessionId).OriginalString, "files", ct) is { ValueKind: JsonValueKind.Array } files
            ? [.. files.EnumerateArray().Select(Read)]
            : [];

    public async Task<Stream?> OpenAsync(string sessionId, string fileId, CancellationToken ct = default)
    {
        var response = await _http.GetAsync(File(sessionId, fileId), HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.NotFound)
        {
            response.Dispose();
            return null;
        }

        response.EnsureSuccessStatusCode();
        // Disposing the stream releases the response.
        return await response.Content.ReadAsStreamAsync(ct);
    }

    public async Task<bool> RemoveAsync(string sessionId, string fileId, CancellationToken ct = default)
    {
        using var response = await server.SendAsync(HttpMethod.Delete, File(sessionId, fileId).OriginalString, ct: ct);
        if (response.StatusCode is HttpStatusCode.NotFound)
            return false;
        if (ServerApi.IsRefusal(response))
            throw new ChatFileException((await ServerApi.ReadRefusalAsync(response, ct)).Message);
        response.EnsureSuccessStatusCode();
        return true;
    }

    private static Uri Files(string sessionId) => new(ServerApi.Path($"v1/sessions/{sessionId}/files"), UriKind.Relative);

    private static Uri File(string sessionId, string fileId) => new(ServerApi.Path($"v1/sessions/{sessionId}/files/{fileId}"), UriKind.Relative);

    private static ChatFile Read(JsonElement file) => new(
        file.GetProperty("id").GetString()!,
        file.GetProperty("name").GetString()!,
        file.GetProperty("size").GetInt64(),
        file.GetProperty("added_at").GetDateTimeOffset(),
        UserId: null,
        [.. file.GetProperty("message_ids").EnumerateArray().Select(m => m.GetString()!)]);
}
