using System.Globalization;
using System.Text;
using Sovrant.Api.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Onboarding;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Preferences;

/// <summary>Phase 158: the name a person chose to be shown by, kept with their preferences.</summary>
public static class PersonName
{
    public const int MaxLength = 60;

    /// <summary>One line, no control or invisible formatting characters, at most <see cref="MaxLength"/> characters.</summary>
    public static string Clean(string? name)
    {
        var text = new StringBuilder();
        foreach (var rune in (name ?? string.Empty).EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                if (text.Length > 0 && text[^1] != ' ') text.Append(' ');
            }
            else if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format)
                     && text.Length + rune.Utf16SequenceLength <= MaxLength)
            {
                text.Append(rune.ToString());
            }
        }
        return text.ToString().Trim();
    }

    /// <summary>The chosen name, or null when the person has not set one.</summary>
    public static async Task<string?> GetChosenAsync(IUserPreferenceStore prefs, string userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        var name = Clean(await prefs.GetAsync(userId, UserPreferenceKeys.DisplayName, ct).ConfigureAwait(false));
        return name.Length == 0 ? null : name;
    }

    /// <summary>The chosen name, else the part of the email before '@'.</summary>
    public static async Task<string> GetAsync(IUserPreferenceStore prefs, string userId, string? email = null, CancellationToken ct = default) =>
        await GetChosenAsync(prefs, userId, ct).ConfigureAwait(false) ?? OnboardingService.DisplayName(email ?? userId);

    /// <summary>How teammates see someone: "Alex Morgan (alex@example.com)", or just the email. The email stays, because anyone can pick any name.</summary>
    public static async Task<string> LabelAsync(IUserPreferenceStore prefs, string userId, string? email = null, CancellationToken ct = default) =>
        await GetChosenAsync(prefs, userId, ct).ConfigureAwait(false) is { } name ? $"{name} ({email ?? userId})" : email ?? userId;

    /// <summary>The short form of a <see cref="LabelAsync"/>: the name, or the part of the email before '@'.</summary>
    public static string FromLabel(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        var email = label.LastIndexOf(" (", StringComparison.Ordinal);
        return email > 0 && label.EndsWith(')') ? label[..email] : OnboardingService.DisplayName(label);
    }

    /// <summary>Saves the name and returns it as stored. An empty name goes back to the email's.</summary>
    public static async Task<string> SetAsync(IUserPreferenceStore prefs, string userId, string? name, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        var clean = Clean(name);
        if (clean.Length == 0)
            await prefs.DeleteAsync(userId, UserPreferenceKeys.DisplayName, ct).ConfigureAwait(false);
        else
            await prefs.SetAsync(userId, UserPreferenceKeys.DisplayName, clean, ct).ConfigureAwait(false);
        return clean;
    }
}

/// <summary>
/// Phase 158: a person's own chat defaults. An install-wide value set by an admin wins over the person's;
/// null means neither was set and the install default applies.
/// </summary>
public sealed record ChatDefaults(int? MaxTokens, WebSearchBackend? WebSearch, bool IntentCheck,
    bool MaxTokensSetByAdmin = false, bool WebSearchSetByAdmin = false)
{
    /// <summary>The range offered in Settings, the same as in workspace settings.</summary>
    public const int MinTokens = 256;
    public const int MaxTokensLimit = 128_000;

    /// <summary>The web searches a person can choose from.</summary>
    public static IReadOnlyList<WebSearchBackend> WebSearchChoices { get; } =
        [WebSearchBackend.Auto, WebSearchBackend.Brave, WebSearchBackend.Firecrawl, WebSearchBackend.Native, WebSearchBackend.Off];

    public static async Task<ChatDefaults> LoadAsync(
        string userId, IUserPreferenceStore prefs, IWorkspaceSettingsStore? settings, WebSearchOptions? install = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        int? adminTokens = null;
        WebSearchBackend? adminSearch = null;
        if (settings is not null)
        {
            adminTokens = ParseTokens(await settings.GetGlobalAsync(WorkspaceSettingsKeys.GeneralMaxTokens, ct).ConfigureAwait(false));
            adminSearch = ParseSearch(await settings.GetGlobalAsync(WorkspaceSettingsKeys.GeneralWebSearchBackend, ct).ConfigureAwait(false));
        }
        // Web search switched off for the whole install stays off: a personal choice can't turn it back on.
        if (install?.Backend == WebSearchBackend.Off)
            adminSearch = WebSearchBackend.Off;
        var tokens = adminTokens ?? ParseTokens(await prefs.GetAsync(userId, UserPreferenceKeys.MaxTokens, ct).ConfigureAwait(false));
        var search = adminSearch ?? ParseSearch(await prefs.GetAsync(userId, UserPreferenceKeys.WebSearch, ct).ConfigureAwait(false));
        var check = await prefs.GetAsync(userId, UserPreferenceKeys.IntentCheck, ct).ConfigureAwait(false) != "false";
        return new ChatDefaults(tokens, search, check, adminTokens is not null, adminSearch is not null);
    }

    /// <summary>The words for a web search choice.</summary>
    public static string Describe(WebSearchBackend search) => search switch
    {
        WebSearchBackend.Brave => "Brave",
        WebSearchBackend.Firecrawl => "Firecrawl",
        WebSearchBackend.Native => "The model's own",
        WebSearchBackend.Off => "Off",
        _ => "Auto",
    };

    /// <summary>Makes a conversation use these defaults. Only that conversation is changed, never the shared configuration.</summary>
    public void ApplyTo(SessionConfig session)
    {
        ArgumentNullException.ThrowIfNull(session);
        session.MaxTokens = MaxTokens;
        session.WebSearch = WebSearch;
        session.IntentCheck = IntentCheck;
    }

    /// <summary>Saves the person's limit, kept inside the offered range, and returns what was stored.</summary>
    public static async Task<int> SaveMaxTokensAsync(IUserPreferenceStore prefs, string userId, int tokens, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(prefs);
        var kept = Math.Clamp(tokens, MinTokens, MaxTokensLimit);
        await prefs.SetAsync(userId, UserPreferenceKeys.MaxTokens, kept.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
        return kept;
    }

    private static int? ParseTokens(string? raw) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? PreferenceValidation.ClampMaxTokens(n) : null;

    private static WebSearchBackend? ParseSearch(string? raw) =>
        Enum.TryParse<WebSearchBackend>(raw, ignoreCase: true, out var b) && Enum.IsDefined(b) ? b : null;
}
