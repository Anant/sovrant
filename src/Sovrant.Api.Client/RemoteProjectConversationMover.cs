using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;

namespace Sovrant.Client.Remote;

/// <summary>
/// Phase 149 — <see cref="IProjectConversationMover"/> over <c>PUT /v1/sessions/{id}/project</c> and
/// <c>GET /v1/sessions/{id}/move-impact</c>. The server applies the access rules; refusals come back as the same
/// <see cref="ProjectException"/> / <see cref="SessionFolderException"/> the embedded mover would raise.
/// </summary>
public sealed class RemoteProjectConversationMover : IProjectConversationMover
{
    private readonly HttpClient _http;

    public RemoteProjectConversationMover(IHttpClientFactory httpClientFactory)
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);
        _http = httpClientFactory.CreateClient("SovrantApi");
    }

    public async Task<MoveImpact> AssessAsync(string userId, string sessionId, string? toProjectId, CancellationToken ct = default)
    {
        var query = toProjectId is null ? string.Empty : $"?project_id={Uri.EscapeDataString(toProjectId)}";
        using var response = await _http.GetAsync(new Uri($"/v1/sessions/{Uri.EscapeDataString(sessionId)}/move-impact{query}", UriKind.Relative), ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw await ErrorAsync(response, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return ReadImpact(doc.RootElement);
    }

    public async Task MoveAsync(string userId, string sessionId, string? toProjectId, string? toFolderId, bool confirmWidening = false, bool makePrivate = false, CancellationToken ct = default)
    {
        using var content = new StringContent(
            JsonSerializer.Serialize(new { project_id = toProjectId, folder_id = toFolderId, confirm_widening = confirmWidening, make_private = makePrivate }),
            Encoding.UTF8, "application/json");
        using var response = await _http.PutAsync(new Uri($"/v1/sessions/{Uri.EscapeDataString(sessionId)}/project", UriKind.Relative), content, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw await ErrorAsync(response, ct).ConfigureAwait(false);
    }

    private static MoveImpact ReadImpact(JsonElement e)
    {
        var widens = e.TryGetProperty("widens_access", out var w) && w.ValueKind == JsonValueKind.True;
        IReadOnlyList<string>? readers = e.TryGetProperty("new_readers", out var r) && r.ValueKind == JsonValueKind.Array
            ? r.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList()
            : null;
        return widens ? new MoveImpact(true, readers) : MoveImpact.None;
    }

    /// <summary>Maps the server's <c>code</c> back to the exception the embedded mover would have thrown.</summary>
    private static async Task<Exception> ErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string? code = null;
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            code = doc.RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;
        }
        catch (JsonException)
        {
            // not a JSON body: fall through to NotFound
        }

        return code switch
        {
            "no_access" => new ProjectException(ProjectError.NoAccess),
            "confirmation_required" => new ProjectException(ProjectError.ConfirmationRequired),
            "not_lead" => new ProjectException(ProjectError.NotLead),
            "no_lead" => new ProjectException(ProjectError.NoLead),
            "wrong_project" => new SessionFolderException(SessionFolderError.WrongProject),
            _ => new ProjectException(ProjectError.NotFound),
        };
    }
}
