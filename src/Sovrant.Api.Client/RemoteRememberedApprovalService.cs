using System.Net.Http.Json;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Client.Remote;

/// <summary>What the signed-in person asked the server to remember (Phase 161).</summary>
public sealed class RemoteRememberedApprovalService(IHttpClientFactory httpClientFactory, RemoteFolderService folders) : IRememberedApprovalService
{
    private readonly HttpClient _http = httpClientFactory.CreateClient("SovrantApi");

    public async Task<IReadOnlyList<RememberedApprovalItem>> ListAsync(string userId, CancellationToken ct = default) =>
        [.. (await _http.GetFromJsonAsync<RememberedApprovalsDto>(new Uri("/v1/users/me/approvals", UriKind.Relative), ct))?.Approvals
            .Select(a => new RememberedApprovalItem(a.Id, a.Kind, a.Value, a.Holds)) ?? []];

    public async Task RevokeAsync(string userId, string approvalId, CancellationToken ct = default)
    {
        using var response = await _http.DeleteAsync(new Uri($"/v1/users/me/approvals/{Uri.EscapeDataString(approvalId)}", UriKind.Relative), ct);
        response.EnsureSuccessStatusCode();
        folders.NotifyChanged(); // It may have been a folder allowed for an open chat.
    }

    /// <summary>Only Governance shows this, and that page is the server's own.</summary>
    public Task<int> CountCommandsAsync(CancellationToken ct = default) =>
        throw new NotSupportedException("Governance is managed on the server.");
}
