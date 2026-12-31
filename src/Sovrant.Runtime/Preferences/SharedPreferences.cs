using Sovrant.Api.Config;

namespace Sovrant.Runtime.Preferences;

/// <summary>
/// The preferences a server keeps for a person, so they are the same in every app, with their names in the API.
/// Everything else, such as theme and motion, stays with the browser or device.
/// </summary>
public static class SharedPreferences
{
    /// <summary>API name to preference key.</summary>
    public static IReadOnlyDictionary<string, string> Keys { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["display_name"] = UserPreferenceKeys.DisplayName,
        ["max_tokens"] = UserPreferenceKeys.MaxTokens,
        ["web_search"] = UserPreferenceKeys.WebSearch,
        ["intent_check"] = UserPreferenceKeys.IntentCheck,
        ["reply_charts"] = UserPreferenceKeys.ReplyCharts,
        ["follow_folder_instructions"] = UserPreferenceKeys.FollowFolderInstructions,
        ["check_code_changes"] = UserPreferenceKeys.CheckCodeChanges,
    };
}

/// <summary>A preference store that knows what an admin set for everyone, because the workspace settings are elsewhere.</summary>
public interface IAdminSetDefaults
{
    Task<(int? MaxTokens, WebSearchBackend? WebSearch)> GetAdminSetAsync(CancellationToken ct = default);
}

/// <summary>The preferences of a person signed in to a server: the shared ones are kept there, the rest here.</summary>
public interface IServerPreferences : IUserPreferenceStore, IAdminSetDefaults;
