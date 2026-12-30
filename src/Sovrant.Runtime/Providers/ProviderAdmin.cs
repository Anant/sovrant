using System.Net.Http.Headers;
using System.Text.Json;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Providers;

/// <summary><see cref="IProviderAdmin"/> over this install's own stores.</summary>
internal sealed class ProviderAdmin(
    IProviderProfileStore profiles,
    ICredentialStore credentials,
    IWorkspaceSettingsStore settings,
    IWorkspaceService workspaces,
    IUserService users,
    Func<HttpClient> probe) : IProviderAdmin
{
    private const int DefaultMaxTokens = 32000;
    private const string AddressMovedProblem = "Type the API key again when the address changes to another server.";

    public async Task<IReadOnlyList<ProviderInfo>> ListAsync(CancellationToken ct = default)
    {
        var teams = await TeamIdsAsync(ct).ConfigureAwait(false);
        var list = new List<ProviderInfo>();
        foreach (var profile in await ProfilesAsync(ct).ConfigureAwait(false))
            list.Add(await InfoAsync(profile, teams, ct).ConfigureAwait(false));
        return list;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "Provider ids are lower case.")]
    public async Task<ProviderAdminResult> AddAsync(string userId, ProviderDraft draft, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(draft);
        var kind = (draft.Kind ?? string.Empty).Trim();
        if (kind.Length == 0) return ProviderAdminResult.Fail("Choose the kind of provider.");
        var name = string.IsNullOrWhiteSpace(draft.Name) ? kind : draft.Name.Trim();
        var url = (draft.BaseUrl ?? string.Empty).Trim();
        if (url.Length > 0 && Origin(url) is null) return ProviderAdminResult.Fail("The address must start with http:// or https://.");
        var key = (draft.ApiKey ?? string.Empty).Trim();
        if (key.Length == 0 && kind is not ("Ollama" or "LM Studio")) return ProviderAdminResult.Fail("Please enter an API key.");
        var teams = await TeamIdsAsync(ct).ConfigureAwait(false);
        if (draft.TeamWorkspaceIds?.Any(w => !teams.Contains(w)) == true) return ProviderAdminResult.Fail("There is no such team workspace.");

        var id = new string([.. $"{kind}-{name}".ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]).Trim('-');
        if (id.Length == 0) return ProviderAdminResult.Fail("Give the provider a name with letters or digits.");
        if (await profiles.GetAsync(id, ct).ConfigureAwait(false) is not null)
            return ProviderAdminResult.Fail("There is already a provider with that name.");

        var now = DateTimeOffset.UtcNow;
        var profile = new ProviderProfile(id, userId, name, kind, url, null, DefaultMaxTokens, $"provider.{id}.api_key", now, now);
        await credentials.StoreAsync(profile.CredentialId, key, ct).ConfigureAwait(false);
        await profiles.CreateAsync(profile, ct).ConfigureAwait(false);
        await ProviderEditing.SetAvailabilityAsync(settings, id, teams,
            new ProviderAvailability(new HashSet<string>(draft.TeamWorkspaceIds ?? [], StringComparer.Ordinal), draft.InDefaultSet), ct).ConfigureAwait(false);
        return new(await InfoAsync(profile, teams, ct).ConfigureAwait(false), null);
    }

    public async Task<ProviderAdminResult> UpdateAsync(string id, ProviderChange change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (await FindAsync(id, ct).ConfigureAwait(false) is not { } existing) return ProviderAdminResult.Missing;
        var teams = await TeamIdsAsync(ct).ConfigureAwait(false);
        if (change.TeamWorkspaceIds?.Any(w => !teams.Contains(w)) == true) return ProviderAdminResult.Fail("There is no such team workspace.");

        var url = change.BaseUrl?.Trim() ?? existing.BaseUrl;
        if (string.IsNullOrWhiteSpace(change.ApiKey) && url.Length > 0 && Origin(url) != Origin(existing.BaseUrl)
            && await HasKeyAsync(existing, ct).ConfigureAwait(false))
        {
            return ProviderAdminResult.Fail(AddressMovedProblem);
        }

        var saved = await ProviderEditing.SaveAsync(profiles, credentials,
            new ProviderEdit(id, change.Name ?? existing.Name, url, change.ApiKey), ct).ConfigureAwait(false);
        if (!saved.Saved) return ProviderAdminResult.Fail(saved.Problem ?? "Could not save.");

        if (change.TeamWorkspaceIds is not null || change.InDefaultSet is not null)
        {
            var now = await ProviderEditing.GetAvailabilityAsync(settings, id, teams, ct).ConfigureAwait(false);
            await ProviderEditing.SetAvailabilityAsync(settings, id, teams, new ProviderAvailability(
                change.TeamWorkspaceIds is null ? now.TeamWorkspaceIds : new HashSet<string>(change.TeamWorkspaceIds, StringComparer.Ordinal),
                change.InDefaultSet ?? now.InPersonalDefaultSet), ct).ConfigureAwait(false);
        }

        var updated = await profiles.GetAsync(id, ct).ConfigureAwait(false) ?? existing;
        return new(await InfoAsync(updated, teams, ct).ConfigureAwait(false), null);
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        if (await FindAsync(id, ct).ConfigureAwait(false) is not { } profile) return false;
        await ProviderEditing.SetAvailabilityAsync(settings, id, await TeamIdsAsync(ct).ConfigureAwait(false),
            new ProviderAvailability(new HashSet<string>(StringComparer.Ordinal), false), ct).ConfigureAwait(false);
        await profiles.DeleteAsync(id, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(profile.CredentialId))
            await credentials.DeleteAsync(profile.CredentialId, ct).ConfigureAwait(false);
        return true;
    }

    public async Task<ProviderTestResult> TestAsync(string id, string? baseUrl = null, string? apiKey = null, CancellationToken ct = default)
    {
        if (await FindAsync(id, ct).ConfigureAwait(false) is not { } profile)
            return new(false, "That provider no longer exists.");
        var url = string.IsNullOrWhiteSpace(baseUrl) ? profile.BaseUrl : baseUrl.Trim();
        var key = apiKey?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            // The stored key is only ever sent to the server it was saved for.
            if (Origin(url) != Origin(profile.BaseUrl) && await HasKeyAsync(profile, ct).ConfigureAwait(false))
                return new(false, AddressMovedProblem);
            key = await credentials.RetrieveAsync(profile.CredentialId, ct).ConfigureAwait(false);
        }

        using var http = probe();
        return await ProviderEditing.TestAsync(http, url, key, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(string id, CancellationToken ct = default)
    {
        if (await FindAsync(id, ct).ConfigureAwait(false) is not { } profile || Origin(profile.BaseUrl) is null)
            return [];
        try
        {
            using var http = probe();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(profile.BaseUrl.TrimEnd('/') + "/models"));
            var key = await credentials.RetrieveAsync(profile.CredentialId, ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(key))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());
            using var response = await http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return [];
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
            return [.. data.EnumerateArray()
                .Select(m => m.ValueKind == JsonValueKind.Object && m.TryGetProperty("id", out var v) ? v.GetString() : null)
                .OfType<string>().Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or FormatException
            || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return [];
        }
    }

    public async Task<IReadOnlyList<string>> GetAllowedAsync(string? workspaceId, CancellationToken ct = default)
    {
        var raw = workspaceId is null
            ? await settings.GetGlobalAsync(WorkspaceSettingsKeys.PersonalDefaultProfileIds, ct).ConfigureAwait(false)
            : await settings.GetAsync(workspaceId, WorkspaceSettingsKeys.EnabledProviderProfileIds, ct).ConfigureAwait(false);
        return (raw ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public async Task<string?> SetAllowedAsync(string? workspaceId, IReadOnlyList<string> providerIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(providerIds);
        if (workspaceId is not null
            && (await workspaces.ListAllAsync(ct).ConfigureAwait(false)).All(w => w.WorkspaceId != workspaceId))
        {
            return "There is no such workspace.";
        }
        var known = (await ProfilesAsync(ct).ConfigureAwait(false)).Select(p => p.ProfileId).ToHashSet(StringComparer.Ordinal);
        if (providerIds.Any(id => !known.Contains(id)))
            return "There is no such provider.";

        var value = string.Join(',', providerIds.Distinct(StringComparer.Ordinal));
        if (workspaceId is null)
        {
            await settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.PersonalDefaultProfileIds, value, ct)
                .ConfigureAwait(false);
        }
        else
        {
            await settings.SetAsync(workspaceId, WorkspaceSettingsKeys.EnabledProviderProfileIds, value, ct).ConfigureAwait(false);
        }

        return null;
    }

    // The providers admins set up. Members have none of their own.
    private async Task<IReadOnlyList<ProviderProfile>> ProfilesAsync(CancellationToken ct)
    {
        var list = new List<ProviderProfile>();
        foreach (var admin in (await users.ListAsync(ct: ct).ConfigureAwait(false))
            .Where(u => string.Equals(u.Role, "admin", StringComparison.OrdinalIgnoreCase)))
        {
            list.AddRange(await profiles.ListAsync(admin.UserId, ct).ConfigureAwait(false));
        }

        return [.. list.OrderBy(p => p.CreatedAt)];
    }

    private async Task<ProviderProfile?> FindAsync(string id, CancellationToken ct) =>
        (await ProfilesAsync(ct).ConfigureAwait(false)).FirstOrDefault(p => string.Equals(p.ProfileId, id, StringComparison.Ordinal));

    private async Task<HashSet<string>> TeamIdsAsync(CancellationToken ct) =>
        (await workspaces.ListAllAsync(ct).ConfigureAwait(false))
            .Where(w => w.Type != WorkspaceType.Personal)
            .Select(w => w.WorkspaceId)
            .ToHashSet(StringComparer.Ordinal);

    private async Task<bool> HasKeyAsync(ProviderProfile profile, CancellationToken ct) =>
        !string.IsNullOrEmpty(await credentials.RetrieveAsync(profile.CredentialId, ct).ConfigureAwait(false));

    private async Task<ProviderInfo> InfoAsync(ProviderProfile profile, HashSet<string> teams, CancellationToken ct)
    {
        var where = await ProviderEditing.GetAvailabilityAsync(settings, profile.ProfileId, teams, ct).ConfigureAwait(false);
        return new(profile.ProfileId, profile.Name, profile.ProviderKind, profile.BaseUrl,
            await HasKeyAsync(profile, ct).ConfigureAwait(false), [.. where.TeamWorkspaceIds], where.InPersonalDefaultSet);
    }

    /// <summary>Scheme, host and port of an http address, or null.</summary>
    private static string? Origin(string url) =>
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.GetLeftPart(UriPartial.Authority).ToUpperInvariant()
            : null;
}
