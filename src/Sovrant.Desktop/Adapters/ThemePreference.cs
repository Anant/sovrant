using Avalonia;
using Avalonia.Styling;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Preferences;

namespace Sovrant.Desktop.Adapters;

/// <summary>
/// The saved light or dark choice. Settings used to switch the theme in memory only, so a person who chose light got dark again at the
/// next launch. The choice is now stored per user (<see cref="UserPreferenceKeys.Theme"/>) and applied once the person is signed in.
/// </summary>
public static class ThemePreference
{
    public const string Dark = "dark";
    public const string Light = "light";

    /// <summary>The stored word for a theme.</summary>
    public static string Format(bool isDark) => isDark ? Dark : Light;

    /// <summary>The theme for a stored value; anything missing or unrecognised keeps the app default (dark).</summary>
    public static ThemeVariant Parse(string? stored) =>
        string.Equals(stored?.Trim(), Light, StringComparison.OrdinalIgnoreCase) ? ThemeVariant.Light : ThemeVariant.Dark;

    /// <summary>Reads the signed-in person's choice and applies it. Best effort: a missing store or value leaves the theme alone.</summary>
    public static async Task ApplySavedAsync(IServiceProvider services, string userId)
    {
        try
        {
            var prefs = services.GetService<IUserPreferenceStore>();
            if (prefs is null || Application.Current is null) return;
            var stored = await prefs.GetAsync(userId, UserPreferenceKeys.Theme).ConfigureAwait(true);
            if (stored is null) return;
            Application.Current.RequestedThemeVariant = Parse(stored);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The theme is cosmetic; never block sign-in on it.
        }
    }
}
