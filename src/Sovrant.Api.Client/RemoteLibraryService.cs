using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Client.Remote;

/// <summary>
/// The Library on a server (Phase 146). The server decides what the signed-in person can see and change; what a
/// chat searches and reads happens there too, so those calls are not offered here.
/// </summary>
public sealed class RemoteLibraryService : ILibraryService
{
    private readonly HttpClient _http;
    private readonly string[] _extensions;

    // Which chat a LibraryChat was made for, so the skill service can ask the server about that session.
    internal static readonly ConditionalWeakTable<LibraryChat, string> Sessions = [];

    public RemoteLibraryService(IHttpClientFactory httpClientFactory, IEnumerable<ILibraryTextExtractor> extractors)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        _http = httpClientFactory.CreateClient("SovrantApi");
        _extensions = [.. extractors.SelectMany(e => e.Extensions).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    public IReadOnlyCollection<string> Extensions => _extensions;

    public async Task<LibraryViewer?> ViewerAsync(string userId, string workspaceId, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(new Uri(Address("/v1/library/viewer", workspaceId), UriKind.Relative), ct);
        if (ServerApi.IsRefusal(response))
            return null;
        response.EnsureSuccessStatusCode();
        var v = await response.Content.ReadFromJsonAsync<Viewer>(Json, ct);
        return v is null ? null : new LibraryViewer(v.UserId, v.WorkspaceId, v.Role, v.Projects, v.ServerAdmin);
    }

    public async Task<IReadOnlyList<LibraryItem>> ListAsync(LibraryViewer viewer, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, Address("/v1/library", viewer), null, ct);
        var answer = await response.Content.ReadFromJsonAsync<ItemList>(Json, ct);
        return answer?.Items.Select(i => i.ToItem()).ToList() ?? [];
    }

    public async Task<LibraryItem> AddDocumentAsync(LibraryViewer viewer, LibraryAudience audience, string fileName, byte[] content,
        string source = "upload", CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(audience);
        var address = Address("/v1/library/documents", viewer)
            + $"&file_name={Uri.EscapeDataString(fileName)}&scope={Scope(audience.Scope)}"
            + (audience.ProjectId is null ? string.Empty : $"&project_id={Uri.EscapeDataString(audience.ProjectId)}");
        using var body = new ByteArrayContent(content);
        return await ItemAsync(HttpMethod.Post, address, body, ct);
    }

    public async Task<LibraryItem> AddPageAsync(LibraryViewer viewer, LibraryAudience audience, string name, string text,
        LibraryUse use = LibraryUse.Relevant, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(audience);
        using var body = JsonContent.Create(new { name, text, scope = Scope(audience.Scope), project_id = audience.ProjectId, use = Lower(use) });
        return await ItemAsync(HttpMethod.Post, Address("/v1/library/pages", viewer), body, ct);
    }

    public async Task<LibraryItem> UpdateAsync(LibraryViewer viewer, string itemId, string? name = null, LibraryAudience? audience = null,
        LibraryUse? use = null, string? text = null, CancellationToken ct = default)
    {
        using var body = JsonContent.Create(new
        {
            name,
            text,
            scope = audience is null ? null : Scope(audience.Scope),
            project_id = audience?.ProjectId,
            use = use is null ? null : Lower(use.Value),
        });
        return await ItemAsync(HttpMethod.Patch, Item(viewer, itemId, string.Empty), body, ct);
    }

    public async Task<LibraryItem> ReplaceAsync(LibraryViewer viewer, string itemId, string fileName, byte[] content, CancellationToken ct = default)
    {
        using var body = new ByteArrayContent(content);
        return await ItemAsync(HttpMethod.Put, Item(viewer, itemId, "/content") + $"&file_name={Uri.EscapeDataString(fileName)}", body, ct);
    }

    public async Task RemoveAsync(LibraryViewer viewer, string itemId, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Delete, Item(viewer, itemId, string.Empty), null, ct);
    }

    public async Task<string> GetTextAsync(LibraryViewer viewer, string itemId, CancellationToken ct = default)
    {
        using var response = await SendAsync(HttpMethod.Get, Item(viewer, itemId, "/text"), null, ct);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return answer.GetProperty("text").GetString() ?? string.Empty;
    }

    public Task<LibraryChat?> ChatAsync(string userId, string? sessionId, string? workspaceId, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(userId))
            return Task.FromResult<LibraryChat?>(null);
        var chat = new LibraryChat(userId,
            string.IsNullOrEmpty(workspaceId) ? WorkspaceIdentity.DefaultPersonalFor(userId) : workspaceId, null, true);
        if (!string.IsNullOrEmpty(sessionId))
            Sessions.AddOrUpdate(chat, sessionId);
        return Task.FromResult<LibraryChat?>(chat);
    }

    public Task<IReadOnlyList<LibraryHit>> SearchAsync(LibraryChat chat, string query, int limit = 8, CancellationToken ct = default) =>
        throw ServerApi.OnServerOnly();

    public Task<IReadOnlyList<LibraryHit>?> ReadAsync(LibraryChat chat, string itemId, int fromSeq, int count = 6, CancellationToken ct = default) =>
        throw ServerApi.OnServerOnly();

    public Task<string> NoteAsync(LibraryChat chat, CancellationToken ct = default) => throw ServerApi.OnServerOnly();

    private async Task<LibraryItem> ItemAsync(HttpMethod method, string address, HttpContent body, CancellationToken ct)
    {
        using var response = await SendAsync(method, address, body, ct);
        return (await response.Content.ReadFromJsonAsync<ItemDto>(Json, ct))!.ToItem();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string address, HttpContent? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri(address, UriKind.Relative)) { Content = body };
        var response = await _http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode)
            return response;
        using (response)
        {
            if (!ServerApi.IsRefusal(response) && response.StatusCode is not System.Net.HttpStatusCode.RequestEntityTooLarge)
                response.EnsureSuccessStatusCode();
            var (message, _) = await ServerApi.ReadRefusalAsync(response, ct);
            throw new LibraryException(message);
        }
    }

    private static string Address(string path, LibraryViewer viewer) => Address(path, viewer.WorkspaceId);

    private static string Address(string path, string workspaceId) => $"{path}?workspace_id={Uri.EscapeDataString(workspaceId)}";

    private static string Item(LibraryViewer viewer, string itemId, string suffix) =>
        Address($"/v1/library/{Uri.EscapeDataString(itemId)}{suffix}", viewer);

    private static string Scope(LibraryScope scope) => Lower(scope);

#pragma warning disable CA1308 // the API's values are lower case
    internal static string Lower(Enum value) => value.ToString().ToLowerInvariant();
#pragma warning restore CA1308

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed record Viewer(string UserId, string WorkspaceId, WorkspaceRole Role, Dictionary<string, bool> Projects, bool? ServerAdmin);

    private sealed record ItemList(List<ItemDto> Items);

    private sealed record ItemDto(string ItemId, string WorkspaceId, string? ProjectId, string OwnerUserId, LibraryScope Scope,
        LibraryKind Kind, string Name, string? FileName, LibraryUse Use, string Source, int CharCount, int? PageCount,
        DateTimeOffset AddedAt, DateTimeOffset UpdatedAt)
    {
        public LibraryItem ToItem() => new(ItemId, WorkspaceId, ProjectId, OwnerUserId, Scope, Kind, Name, FileName, Use, Source,
            CharCount, PageCount, AddedAt, UpdatedAt);
    }
}
