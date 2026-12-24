using Avalonia.Styling;
using Sovrant.Desktop.Adapters;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>The system, light or dark choice is saved per user and survives a restart (it used to be forgotten at every launch).</summary>
public sealed class ThemePreferenceTests
{
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    [InlineData("system")]
    public void AStoredWord_RoundTrips(string stored) =>
        Assert.Equal(stored, ThemePreference.Format(ThemePreference.Parse(stored)));

    [Fact]
    public void System_FollowsTheComputer() => Assert.Equal(ThemeVariant.Default, ThemePreference.Parse("System"));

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
}
