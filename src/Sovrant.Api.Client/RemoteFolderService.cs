using System.Net;
using System.Net.Http.Json;
using Sovrant.Runtime.Folders;

namespace Sovrant.Client.Remote;

/// <summary>
/// <see cref="IFolderService"/> over the server's <c>disk-folders</c> endpoints (Phase 161). The folders are on
/// the server, and it always acts for the signed-in person, so user ids are not sent.
/// </summary>
public sealed class RemoteFolderService(IHttpClientFactory httpClientFactory) : IFolderService
{
    private readonly HttpClient _http = httpClientFactory.CreateClient("SovrantApi");

    public event EventHandler? Changed;

    // A server is shared: only an admin changes its folders, in Governance (Phase 167).
    public bool ServerManaged => true;

    /// <summary>Tells open screens to read again, after the server changed a list itself.</summary>
    internal void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public async Task<ChatFolders> GetForChatAsync(string? userId, string? sessionId, CancellationToken ct = default) =>
        ToFolders(await GetListAsync(string.IsNullOrEmpty(sessionId) ? Mine : Chat(sessionId), ct), userId);

    public async Task<ChatFolders> GetAsync(FolderOwner owner, string ownerId, CancellationToken ct = default) =>
        ToFolders(await GetListAsync(List(owner, ownerId), ct), userId: null);

    public Task<string?> AddAsync(FolderOwner owner, string ownerId, string folder, CancellationToken ct = default) =>
        ChangeAsync(HttpMethod.Post, List(owner, ownerId), new { folder }, ct);

    public Task<string?> SetAsync(FolderOwner owner, string ownerId, IReadOnlyList<string> folders, string? saveHere, CancellationToken ct = default) =>
        ChangeAsync(HttpMethod.Put, List(owner, ownerId), new { folders, save_here = saveHere }, ct);

    public Task RemoveAsync(FolderOwner owner, string ownerId, string folder, CancellationToken ct = default) =>
        ChangeAsync(HttpMethod.Delete, List(owner, ownerId) + Query(folder), null, ct);

    public Task<string?> SetSaveHereAsync(FolderOwner owner, string ownerId, string folder, CancellationToken ct = default) =>
        ChangeAsync(HttpMethod.Put, List(owner, ownerId) + "/save-here", new { folder }, ct);

    public Task<string?> AddForChatAsync(string userId, string sessionId, string folder, CancellationToken ct = default) =>
        ChangeAsync(HttpMethod.Post, Chat(sessionId), new { folder }, ct);

    public Task RemoveForChatAsync(string userId, string sessionId, string folder, CancellationToken ct = default) =>
        ChangeAsync(HttpMethod.Delete, Chat(sessionId) + Query(folder), null, ct);

    public Task<bool> CanEditAsync(FolderOwner owner, string ownerId, string userId, CancellationToken ct = default) =>
        Task.FromResult(false);

    public async Task<string?> GetProblemAsync(string folder, CancellationToken ct = default) =>
        (await CheckAsync(Query(folder), ct)).Problem;

    public async Task<string?> SuggestAsync(string? projectName = null, CancellationToken ct = default) =>
        (await CheckAsync(projectName is null ? string.Empty : $"?project_name={Uri.EscapeDataString(projectName)}", ct)).Suggestion;

    public async Task<string?> DescribeAdminLimitAsync(CancellationToken ct = default) => (await GetListAsync(Mine, ct)).AdminLimit;

    private const string Mine = "/v1/users/me/disk-folders";

    private static string List(FolderOwner owner, string ownerId) =>
        owner == FolderOwner.Person ? Mine : $"/v1/projects/{Uri.EscapeDataString(ownerId)}/disk-folders";

    private static string Chat(string sessionId) => $"/v1/sessions/{Uri.EscapeDataString(sessionId)}/disk-folders";

    private static string Query(string folder) => $"?folder={Uri.EscapeDataString(folder)}";

    private static ChatFolders ToFolders(DiskFoldersDto dto, string? userId) =>
        new(dto.Owner, dto.ProjectId, dto.Folders, dto.AddedForChat, dto.SaveHere, dto.AsksFirst) { UserId = userId };

    private async Task<DiskFoldersDto> GetListAsync(string path, CancellationToken ct) =>
        await _http.GetFromJsonAsync<DiskFoldersDto>(new Uri(path, UriKind.Relative), ct) ?? throw new HttpRequestException("The server sent no folder list.");

    private async Task<FolderCheckDto> CheckAsync(string query, CancellationToken ct) =>
        await _http.GetFromJsonAsync<FolderCheckDto>(new Uri("/v1/disk-folders/check" + query, UriKind.Relative), ct) ?? new(null, null);

    /// <summary>Returns why the server refused, or null.</summary>
    private async Task<string?> ChangeAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
            request.Content = JsonContent.Create(body);
        using var response = await _http.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            return (await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(ct))?.GetValueOrDefault("error") ?? "The server refused this.";
        response.EnsureSuccessStatusCode();
        NotifyChanged();
        return null;
    }
}
