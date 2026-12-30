using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Providers;

/// <summary>A provider a person may use, with the models it has.</summary>
public sealed record ProviderModels(
    [property: JsonPropertyName("provider_id")] string ProviderId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("models")] IReadOnlyList<string> Models);

/// <summary>The model for a turn, or why there is none.</summary>
public sealed record TurnPick(ModelPick? Pick, string? Problem);

/// <summary>
/// Which models a person may use in a workspace, and the one they picked (Phase 146 step 3). The pick is theirs and
/// follows them to every app. Nothing is ever picked for anyone.
/// </summary>
public interface IPersonModels
{
    /// <summary>The providers the workspace allows. A null workspace is the person's own.</summary>
    Task<IReadOnlyList<ProviderModels>> ListAsync(string userId, string? workspaceId, CancellationToken ct = default);

    /// <summary>The person's pick, or null when there is none or the workspace doesn't allow it.</summary>
    Task<ModelPick?> GetAsync(string userId, string? workspaceId, CancellationToken ct = default);

    /// <summary>Saves the pick. Returns why not, or null when saved.</summary>
    Task<string?> SetAsync(string userId, string? workspaceId, string providerId, string model, CancellationToken ct = default);
}

public sealed class PersonModels(
    IProviderProfileStore profiles,
    IWorkspaceSettingsStore settings,
    IUserPreferenceStore prefs,
    IProviderAdmin providers) : IPersonModels
{
    public const string NoModel =
        "No model is set. Pick one first, or ask an admin to allow a provider for this workspace.";

    private static readonly TimeSpan s_listFor = TimeSpan.FromMinutes(5);

    // Asking a provider for its models takes a round trip, so an answer is kept for a few minutes.
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<string> Models)> _lists = new(StringComparer.Ordinal);

    public async Task<IReadOnlyList<ProviderModels>> ListAsync(string userId, string? workspaceId, CancellationToken ct = default)
    {
        var result = new List<ProviderModels>();
        foreach (var profile in await AllowedAsync(userId, workspaceId, ct).ConfigureAwait(false))
            result.Add(new(profile.ProfileId, profile.Name, profile.ProviderKind, await ModelsAsync(profile, ct).ConfigureAwait(false)));
        return result;
    }

    public Task<ModelPick?> GetAsync(string userId, string? workspaceId, CancellationToken ct = default) =>
        ModelSelection.ResolveAsync(userId, Workspace(userId, workspaceId), prefs, profiles, settings, ct);

    public async Task<string?> SetAsync(string userId, string? workspaceId, string providerId, string model, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        var profile = (await AllowedAsync(userId, workspaceId, ct).ConfigureAwait(false))
            .FirstOrDefault(p => string.Equals(p.ProfileId, providerId, StringComparison.Ordinal));
        if (profile is null)
            return "This workspace doesn't allow that provider.";
        if (string.IsNullOrWhiteSpace(model) || !PreferenceValidation.IsValidModelName(model))
            return "Choose a model.";
        var known = await ModelsAsync(profile, ct).ConfigureAwait(false);
        if (known.Count > 0 && !known.Contains(model, StringComparer.Ordinal))
            return $"{profile.Name} doesn't have the model '{model}'.";

        await prefs.SetAsync(userId, UserPreferenceKeys.ActiveProviderProfileId, profile.ProfileId, ct).ConfigureAwait(false);
        await prefs.SetAsync(userId, UserPreferenceKeys.Model, model, ct).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// The model a turn runs on: the person's pick, or the one a request names when a provider the workspace
    /// allows has it.
    /// </summary>
    public static async Task<TurnPick> ForTurnAsync(
        IPersonModels models, string userId, string? workspaceId, string? requested, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(models);
        var pick = await models.GetAsync(userId, workspaceId, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(requested))
            return pick is null ? new(null, NoModel) : new(pick, null);
        if (string.Equals(pick?.Model, requested, StringComparison.Ordinal))
            return new(pick, null);

        var having = (await models.ListAsync(userId, workspaceId, ct).ConfigureAwait(false))
            .Where(p => p.Models.Contains(requested, StringComparer.Ordinal))
            .OrderByDescending(p => p.ProviderId == pick?.ProfileId)
            .FirstOrDefault();
        return having is null
            ? new(null, $"This workspace doesn't allow the model '{requested}'.")
            : new(new ModelPick(having.ProviderId, requested), null);
    }

    private Task<IReadOnlyList<ProviderProfile>> AllowedAsync(string userId, string? workspaceId, CancellationToken ct) =>
        profiles.ListUserAndWorkspaceAsync(userId, Workspace(userId, workspaceId), settings, ct);

    private static string Workspace(string userId, string? workspaceId) =>
        string.IsNullOrEmpty(workspaceId) ? WorkspaceIdentity.DefaultPersonalFor(userId) : workspaceId;

    private async Task<IReadOnlyList<string>> ModelsAsync(ProviderProfile profile, CancellationToken ct)
    {
        var key = $"{profile.ProfileId}|{profile.BaseUrl}";
        if (_lists.TryGetValue(key, out var kept) && DateTimeOffset.UtcNow - kept.At < s_listFor)
            return kept.Models;

        var models = await providers.ListModelsAsync(profile.ProfileId, ct).ConfigureAwait(false);
        if (models.Count > 0)
            _lists[key] = (DateTimeOffset.UtcNow, models);
        else if (!string.IsNullOrEmpty(profile.DefaultModel))
            models = [profile.DefaultModel];
        return models;
    }
}
