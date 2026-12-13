using Sovrant.Desktop.Adapters;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>"Show in folder" must work on every desktop OS, not just Windows (the run zip used to launch explorer.exe everywhere).</summary>
public sealed class FileRevealTests
{
    [Fact]
    public void Windows_SelectsTheFileInExplorer()
    {
        var psi = FileReveal.Build(@"C:\Users\me\Downloads\run 1.zip", windows: true, mac: false, isFile: true);
        Assert.Equal("explorer.exe", psi.FileName);
        Assert.Equal(new[] { @"/select,C:\Users\me\Downloads\run 1.zip" }, psi.ArgumentList);
    }

    [Fact]
    public void Windows_OpensAFolderDirectly()
    {
        var psi = FileReveal.Build(@"C:\Users\me\Downloads", windows: true, mac: false, isFile: false);
        Assert.Equal(new[] { @"C:\Users\me\Downloads" }, psi.ArgumentList);
    }

    [Fact]
    public void Mac_RevealsTheFileInFinder_WithoutEscapingQuotes()
    {
        var psi = FileReveal.Build("/Users/me/My \"Docs\"/run.zip", windows: false, mac: true, isFile: true);
        Assert.Equal("open", psi.FileName);
        Assert.Equal(new[] { "-R", "/Users/me/My \"Docs\"/run.zip" }, psi.ArgumentList);
    }

    [Fact]
    public void Linux_OpensTheContainingFolder_NeverExplorer()
    {
        var psi = FileReveal.Build("/home/me/Downloads/run.zip", windows: false, mac: false, isFile: true);
        Assert.NotEqual("explorer.exe", psi.FileName);
        Assert.True(psi.UseShellExecute);
        Assert.Equal(Path.GetDirectoryName("/home/me/Downloads/run.zip"), psi.FileName);
    }

    [Fact]
    public void BlankPath_DoesNothing() => Assert.False(FileReveal.Reveal("  "));
}
