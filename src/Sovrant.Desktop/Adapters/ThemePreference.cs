using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Preferences;

namespace Sovrant.Desktop.Adapters;

/// <summary>
/// How the app looks for the signed-in person: the theme (<see cref="UserPreferenceKeys.Theme"/>) and whether things move
/// (<see cref="UserPreferenceKeys.ReduceMotion"/>). Both are stored per user and applied once the person is signed in.
/// </summary>
public static class ThemePreference
{
    public const string FollowSystem = "system";
    public const string Dark = "dark";
    public const string Light = "light";

    /// <summary>The class a window carries while animations may run; the animated styles ask for it.</summary>
    private const string MotionClass = "motion";

    /// <summary>The stored word for a theme.</summary>
    public static string Format(ThemeVariant? theme) =>
        theme == ThemeVariant.Light ? Light : theme == ThemeVariant.Default ? FollowSystem : Dark;

    /// <summary>The theme for a stored value; anything missing or unrecognised keeps the app default (dark).</summary>
    public static ThemeVariant Parse(string? stored)
    {
        var word = stored?.Trim();
        return string.Equals(word, Light, StringComparison.OrdinalIgnoreCase) ? ThemeVariant.Light
            : string.Equals(word, FollowSystem, StringComparison.OrdinalIgnoreCase) ? ThemeVariant.Default
            : ThemeVariant.Dark;
    }

    /// <summary>The theme in use, as its stored word.</summary>
    public static string Current => Format(Application.Current?.RequestedThemeVariant ?? ThemeVariant.Dark);

    /// <summary>True when the person asked for as little animation as possible.</summary>
    public static bool ReduceMotion { get; private set; }

    /// <summary>Switches the app to a theme; System follows the computer.</summary>
    public static void Apply(string theme)
    {
        if (Application.Current is { } app) app.RequestedThemeVariant = Parse(theme);
    }

    /// <summary>Turns the app's animations off or back on.</summary>
    public static void ApplyReduceMotion(bool reduce)
    {
        ReduceMotion = reduce;
        if (App.MainWindow is { } window) ShowMotion(window);
    }

    /// <summary>Gives a window the animations the person wants.</summary>
    public static void ShowMotion(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.Classes.Set(MotionClass, !ReduceMotion);
    }

    /// <summary>Reads the signed-in person's choices and applies them. Best effort: a missing store or value leaves the theme alone.</summary>
    public static async Task ApplySavedAsync(IServiceProvider services, string userId)
    {
        try
        {
            var prefs = services.GetService<IUserPreferenceStore>();
            if (prefs is null || Application.Current is null) return;
            ApplyReduceMotion(await prefs.GetAsync(userId, UserPreferenceKeys.ReduceMotion).ConfigureAwait(true) == "true");
            var stored = await prefs.GetAsync(userId, UserPreferenceKeys.Theme).ConfigureAwait(true);
            if (stored is null) return;
            Apply(stored);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The look is cosmetic; never block sign-in on it.
        }
    }
}
