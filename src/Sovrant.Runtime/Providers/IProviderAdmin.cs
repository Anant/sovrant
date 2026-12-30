using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace Sovrant.Runtime.Providers;

/// <summary>A provider as an admin sees it. The key is never part of it.</summary>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "BaseUrl persisted as TEXT in SQLite.")]
[SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "BaseUrl persisted as TEXT in SQLite.")]
public sealed record ProviderInfo(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("base_url")] string BaseUrl,
    [property: JsonPropertyName("has_key")] bool HasKey,
    [property: JsonPropertyName("team_workspace_ids")] IReadOnlyList<string> TeamWorkspaceIds,
    [property: JsonPropertyName("in_default_set")] bool InDefaultSet);

/// <summary>A provider to add.</summary>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "BaseUrl persisted as TEXT in SQLite.")]
[SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "BaseUrl persisted as TEXT in SQLite.")]
public sealed record ProviderDraft(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("kind")] string? Kind,
    [property: JsonPropertyName("base_url")] string? BaseUrl,
    [property: JsonPropertyName("api_key")] string? ApiKey = null,
    [property: JsonPropertyName("team_workspace_ids")] IReadOnlyList<string>? TeamWorkspaceIds = null,
    [property: JsonPropertyName("in_default_set")] bool InDefaultSet = false);

/// <summary>Changes to a provider. A blank key keeps the stored one; a null availability leaves it as it is.</summary>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "BaseUrl persisted as TEXT in SQLite.")]
[SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "BaseUrl persisted as TEXT in SQLite.")]
public sealed record ProviderChange(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("base_url")] string? BaseUrl,
    [property: JsonPropertyName("api_key")] string? ApiKey = null,
    [property: JsonPropertyName("team_workspace_ids")] IReadOnlyList<string>? TeamWorkspaceIds = null,
    [property: JsonPropertyName("in_default_set")] bool? InDefaultSet = null);

/// <summary>The saved provider, or why it was not saved.</summary>
public sealed record ProviderAdminResult(ProviderInfo? Provider, string? Problem, bool NotFound = false)
{
    public static ProviderAdminResult Fail(string problem) => new(null, problem);
    public static ProviderAdminResult Missing { get; } = new(null, "That provider no longer exists.", NotFound: true);
}

/// <summary>
/// The providers of an install and which workspaces may use them (Phase 146 step 3). Keys go in and never come out.
/// </summary>
/// <remarks>Callers check that the person is an admin.</remarks>
public interface IProviderAdmin
{
    /// <summary>Every provider an admin set up, the one from the environment included.</summary>
    Task<IReadOnlyList<ProviderInfo>> ListAsync(CancellationToken ct = default);

    /// <summary>Adds a provider, owned by <paramref name="userId"/>.</summary>
    Task<ProviderAdminResult> AddAsync(string userId, ProviderDraft draft, CancellationToken ct = default);

    Task<ProviderAdminResult> UpdateAsync(string id, ProviderChange change, CancellationToken ct = default);

    /// <summary>Removes a provider, its key, and its place in every workspace. False when there is none.</summary>
    Task<bool> DeleteAsync(string id, CancellationToken ct = default);

    /// <summary>Asks the provider whether it answers, with the typed key or else the stored one.</summary>
    [SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "BaseUrl persisted as TEXT in SQLite.")]
    Task<ProviderTestResult> TestAsync(string id, string? baseUrl = null, string? apiKey = null, CancellationToken ct = default);

    /// <summary>The models the provider says it has. Empty when it can't be asked.</summary>
    Task<IReadOnlyList<string>> ListModelsAsync(string id, CancellationToken ct = default);

    /// <summary>
    /// The providers a workspace may use, or with a null id, the default set of every personal workspace.
    /// Once a default set exists, personal workspaces use it and not their own list.
    /// </summary>
    Task<IReadOnlyList<string>> GetAllowedAsync(string? workspaceId, CancellationToken ct = default);

    /// <summary>Sets what <see cref="GetAllowedAsync"/> returns. Returns why not, or null when saved.</summary>
    Task<string?> SetAllowedAsync(string? workspaceId, IReadOnlyList<string> providerIds, CancellationToken ct = default);
}
