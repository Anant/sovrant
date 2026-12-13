using Avalonia.Styling;
using Sovrant.Desktop.Adapters;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>The light or dark choice is saved per user and survives a restart (it used to be forgotten at every launch).</summary>
public sealed class ThemePreferenceTests
{
    [Theory]
    [InlineData(true, "dark")]
    [InlineData(false, "light")]
    public void Format_UsesTheStoredWords(bool isDark, string expected) =>
        Assert.Equal(expected, ThemePreference.Format(isDark));

    [Theory]
    [InlineData("light")]
    [InlineData("Light")]
    [InlineData("  LIGHT ")]
    public void Parse_Light(string stored) => Assert.Equal(ThemeVariant.Light, ThemePreference.Parse(stored));

    [Theory]
    [InlineData("dark")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("solarized")]
    public void Parse_AnythingElse_KeepsTheDarkDefault(string? stored) =>
        Assert.Equal(ThemeVariant.Dark, ThemePreference.Parse(stored));

    [Fact]
    public void RoundTrip_PreservesTheChoice()
    {
        Assert.Equal(ThemeVariant.Light, ThemePreference.Parse(ThemePreference.Format(isDark: false)));
        Assert.Equal(ThemeVariant.Dark, ThemePreference.Parse(ThemePreference.Format(isDark: true)));
    }
}
