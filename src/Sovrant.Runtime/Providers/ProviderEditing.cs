using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Providers;

/// <summary>What the admin changed in the Edit provider form (Phase 153).</summary>
/// <param name="NewApiKey">Null or blank keeps the stored key; the key is never read back into the form.</param>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "BaseUrl persisted as TEXT in SQLite.")]
[SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "BaseUrl persisted as TEXT in SQLite.")]
public sealed record ProviderEdit(string ProfileId, string Name, string BaseUrl, string? NewApiKey = null);

/// <summary>The outcome of a save: the problem to show, or none.</summary>
public sealed record ProviderEditResult(bool Saved, string? Problem)
{
    public static ProviderEditResult Ok { get; } = new(true, null);
    public static ProviderEditResult Fail(string problem) => new(false, problem);
}

/// <summary>Where one provider is switched on: team workspaces by id, and the personal-workspaces default set.</summary>
public sealed record ProviderAvailability(IReadOnlySet<string> TeamWorkspaceIds, bool InPersonalDefaultSet);

/// <summary>The result of Test: whether the provider answered, and a sentence to show.</summary>
public sealed record ProviderTestResult(bool Ok, string Message);

[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "BaseUrl persisted as TEXT in SQLite.")]
/// <summary>
/// Edit-provider logic shared by Web and Desktop: save name, address and (optionally) a replacement key, and
/// switch the provider on or off per workspace. The profile id and credential id never change, so chats and
/// workspace settings that point at the provider keep working.
/// </summary>
public static class ProviderEditing
{
    /// <summary>Saves the form. A blank key leaves the stored key alone.</summary>
    public static async Task<ProviderEditResult> SaveAsync(
        IProviderProfileStore profiles, ICredentialStore credentials, ProviderEdit edit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(edit);

        var name = (edit.Name ?? string.Empty).Trim();
        if (name.Length == 0) return ProviderEditResult.Fail("Give the provider a name.");

        var baseUrl = (edit.BaseUrl ?? string.Empty).Trim();
        if (baseUrl.Length > 0 && !IsHttpUrl(baseUrl))
            return ProviderEditResult.Fail("The address must start with http:// or https://.");

        var existing = await profiles.GetAsync(edit.ProfileId, ct).ConfigureAwait(false);
        if (existing is null) return ProviderEditResult.Fail("That provider no longer exists.");

        var key = (edit.NewApiKey ?? string.Empty).Trim();
        if (key.Length > 0)
            await credentials.StoreAsync(existing.CredentialId, key, ct).ConfigureAwait(false);

        var updated = existing with { Name = name, BaseUrl = baseUrl, UpdatedAt = DateTimeOffset.UtcNow };
        return await profiles.UpdateAsync(updated, ct).ConfigureAwait(false)
            ? ProviderEditResult.Ok
            : ProviderEditResult.Fail("That provider no longer exists.");
    }

    /// <summary>Reads where the provider is switched on, for the given team workspaces.</summary>
    public static async Task<ProviderAvailability> GetAvailabilityAsync(
        IWorkspaceSettingsStore settings, string profileId, IEnumerable<string> teamWorkspaceIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(teamWorkspaceIds);

        var on = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ws in teamWorkspaceIds)
        {
            var raw = await settings.GetAsync(ws, WorkspaceSettingsKeys.EnabledProviderProfileIds, ct).ConfigureAwait(false);
            if (Split(raw).Contains(profileId)) on.Add(ws);
        }
        var defaults = await settings.GetGlobalAsync(WorkspaceSettingsKeys.PersonalDefaultProfileIds, ct).ConfigureAwait(false);
        return new ProviderAvailability(on, Split(defaults).Contains(profileId));
    }

    /// <summary>Makes the stored availability match <paramref name="wanted"/> for the given team workspaces.</summary>
    public static async Task SetAvailabilityAsync(
        IWorkspaceSettingsStore settings, string profileId, IEnumerable<string> teamWorkspaceIds,
        ProviderAvailability wanted, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(teamWorkspaceIds);
        ArgumentNullException.ThrowIfNull(wanted);

        foreach (var ws in teamWorkspaceIds)
        {
            var ids = Split(await settings.GetAsync(ws, WorkspaceSettingsKeys.EnabledProviderProfileIds, ct).ConfigureAwait(false));
            var changed = wanted.TeamWorkspaceIds.Contains(ws) ? ids.Add(profileId) : ids.Remove(profileId);
            if (changed)
                await settings.SetAsync(ws, WorkspaceSettingsKeys.EnabledProviderProfileIds, string.Join(',', ids), ct).ConfigureAwait(false);
        }

        var set = Split(await settings.GetGlobalAsync(WorkspaceSettingsKeys.PersonalDefaultProfileIds, ct).ConfigureAwait(false));
        var setChanged = wanted.InPersonalDefaultSet ? set.Add(profileId) : set.Remove(profileId);
        if (setChanged)
            await settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.PersonalDefaultProfileIds,
                string.Join(',', set), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks the provider's OpenAI-style <c>/models</c> endpoint, with the typed key or else the stored one.
    /// Says in a sentence whether it answered; never includes the key.
    /// </summary>
    public static async Task<ProviderTestResult> TestAsync(
        HttpClient http, string baseUrl, string? apiKey, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        var url = (baseUrl ?? string.Empty).Trim();
        if (!IsHttpUrl(url)) return new ProviderTestResult(false, "Add an address that starts with http:// or https:// first.");

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url.TrimEnd('/') + "/models"));
            var safeKey = new string((apiKey ?? string.Empty).Where(c => c < 128).ToArray()).Trim();
            if (safeKey.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", safeKey);

            using var response = await http.SendAsync(request, cts.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new ProviderTestResult(false, $"The provider rejected the API key ({(int)response.StatusCode}).");
            if (!response.IsSuccessStatusCode)
                return new ProviderTestResult(false, $"The provider answered with an error ({(int)response.StatusCode}).");

            var count = await CountModelsAsync(response, cts.Token).ConfigureAwait(false);
            return new ProviderTestResult(true, count is null ? "Connected." : $"Connected - {count} {(count == 1 ? "model" : "models")} available.");
        }
        catch (OperationCanceledException)
        {
            return new ProviderTestResult(false, "The provider did not answer in time.");
        }
        catch (HttpRequestException)
        {
            return new ProviderTestResult(false, "Could not reach the provider at that address.");
        }
    }

    private static async Task<int?> CountModelsAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            return doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
                ? data.GetArrayLength() : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private static HashSet<string> Split(string? raw) =>
        new(string.IsNullOrEmpty(raw)
            ? []
            : raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal);
}
