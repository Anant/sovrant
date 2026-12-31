using Sovrant.Runtime.Config;

namespace Sovrant.Runtime.Tests.Config;

/// <summary>Diagnostics shows each path once, in the style of the operating system it runs on (no mixed slashes).</summary>
public sealed class DisplayPathTests
{
    private static readonly char Sep = Path.DirectorySeparatorChar;
    private static readonly char Other = Sep == '/' ? '\\' : '/';

    [Fact]
    public void Blank_IsEmpty()
    {
        Assert.Equal(string.Empty, DisplayPath.Normalize(null));
        Assert.Equal(string.Empty, DisplayPath.Normalize("   "));
    }

    [Fact]
    public void AbsolutePath_UsesOnlyThePlatformSeparator_OnWindows()
    {
        if (!OperatingSystem.IsWindows()) return; // on Linux and macOS a backslash is a legal filename character, so it is left alone
        var shown = DisplayPath.Normalize("C:/Users/alex.morgan/AppData/Local/Temp/sovrant-153/sovrant.db");
        Assert.Equal(@"C:\Users\alex.morgan\AppData\Local\Temp\sovrant-153\sovrant.db", shown);
        Assert.DoesNotContain('/', shown);
    }

    [Fact]
    public void MixedSeparators_AreMadeConsistent_OnWindows()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(@"C:\work\data\artifacts", DisplayPath.Normalize(@"C:\work/data\artifacts"));
    }

    [Fact]
    public void TrailingSeparator_AndDotSegments_AreResolved()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        var typed = $"{root}work{Sep}data{Sep}..{Sep}logs{Sep}";
        Assert.Equal($"{root}work{Sep}logs", DisplayPath.Normalize(typed));
    }

    [Fact]
    public void RootIsKeptIntact()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.Equal(root, DisplayPath.Normalize(root));
    }

    [Fact]
    public void Tilde_ExpandsToTheHomeFolder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.Combine(home, ".sovrant", "data"), DisplayPath.Normalize("~/.sovrant/data"));
        Assert.Equal(home, DisplayPath.Normalize("~"));
    }

    [Fact]
    public void RelativePath_BecomesAbsolute()
    {
        var shown = DisplayPath.Normalize("data/sovrant.db");
        Assert.True(Path.IsPathRooted(shown));
        Assert.EndsWith($"{Sep}data{Sep}sovrant.db", shown, StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidPath_IsReturnedAsTyped_NotThrown()
    {
        var bad = "bad\0path";
        Assert.Equal(bad, DisplayPath.Normalize(bad));
    }

    [Fact]
    public void Output_NeverContainsTheOtherSeparator_ForNormalPaths()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.DoesNotContain(Other, DisplayPath.Normalize("C:/a/b/c"));
    }
}
