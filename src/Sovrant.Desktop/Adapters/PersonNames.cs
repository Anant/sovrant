using Sovrant.Runtime.Preferences;

namespace Sovrant.Desktop.Adapters;

/// <summary>Phase 158: how this app shows other people, with the names they chose.</summary>
internal static class PersonNames
{
    /// <summary>"Alex Morgan (alex@example.com)", or just the email. Connected to a server, names are not available yet.</summary>
    public static async Task<string> LabelAsync(string userId, string? email = null)
    {
        if (App.IsConnectedToServer || App.Services?.GetService(typeof(IUserPreferenceStore)) is not IUserPreferenceStore prefs)
            return email ?? userId;
        return await PersonName.LabelAsync(prefs, userId, email).ConfigureAwait(false);
    }
}
