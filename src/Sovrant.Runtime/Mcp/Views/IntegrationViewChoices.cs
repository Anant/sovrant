using Sovrant.Runtime.Preferences;

namespace Sovrant.Runtime.Mcp.Views;

/// <summary>The integrations a person said may always show their views, kept in their preferences.</summary>
public static class IntegrationViewChoices
{
    public static async Task<bool> IsAlwaysAsync(IUserPreferenceStore prefs, string userId, string server, CancellationToken ct = default) =>
        (await ReadAsync(prefs, userId, ct).ConfigureAwait(false)).Contains(server, StringComparer.Ordinal);

    public static async Task AllowAlwaysAsync(IUserPreferenceStore prefs, string userId, string server, CancellationToken ct = default)
    {
        var servers = (await ReadAsync(prefs, userId, ct).ConfigureAwait(false)).Append(server).Distinct(StringComparer.Ordinal);
        await prefs.SetAsync(userId, UserPreferenceKeys.ViewsAlways, string.Join('\n', servers), ct).ConfigureAwait(false);
    }

    private static async Task<string[]> ReadAsync(IUserPreferenceStore prefs, string userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        return (await prefs.GetAsync(userId, UserPreferenceKeys.ViewsAlways, ct).ConfigureAwait(false))
            ?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [];
    }
}
