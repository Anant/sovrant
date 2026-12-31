using Sovrant.Runtime.Config;

namespace Sovrant.Runtime.Tests.Config;

/// <summary>The "is it inside this folder?" check used for the artifact store and run folders.</summary>
public sealed class PathGuardTests
{
    private static readonly char Sep = Path.DirectorySeparatorChar;
    private static readonly string Top = Path.GetPathRoot(Path.GetTempPath())!;
    private static string P(params string[] parts) => Top + string.Join(Sep, parts);

    [Fact]
    public void ChildAndGrandchild_AreInside()
    {
        Assert.True(PathGuard.IsUnder(P("data", "artifacts"), P("data", "artifacts", "ws", "run", "a.txt")));
        Assert.True(PathGuard.IsUnder(P("data", "artifacts"), P("data", "artifacts", "a.txt")));
    }

    [Fact]
    public void TheRootItself_IsInside_WithOrWithoutTrailingSeparator()
    {
        Assert.True(PathGuard.IsUnder(P("data", "artifacts"), P("data", "artifacts")));
        Assert.True(PathGuard.IsUnder(P("data", "artifacts") + Sep, P("data", "artifacts")));
        Assert.True(PathGuard.IsUnder(P("data", "artifacts"), P("data", "artifacts") + Sep));
    }

    [Fact]
    public void ASiblingWithTheSamePrefix_IsNotInside()
    {
        Assert.False(PathGuard.IsUnder(P("data", "artifacts"), P("data", "artifacts-other", "x.txt")));
        Assert.False(PathGuard.IsUnder(P("data", "artifacts"), P("data", "artifacts2")));
    }

    [Fact]
    public void DotDotSegments_AreResolvedBeforeComparing()
    {
        Assert.False(PathGuard.IsUnder(P("data", "artifacts"), P("data", "artifacts", "..", "secrets", "k")));
        Assert.False(PathGuard.IsUnder(P("data", "artifacts"), P("data", "artifacts", "..", "artifacts-other", "k")));
        Assert.True(PathGuard.IsUnder(P("data", "artifacts"), P("data", "artifacts", "ws", "..", "a.txt")));
    }

    [Fact]
    public void ParentAndUnrelatedFolders_AreNotInside()
    {
        Assert.False(PathGuard.IsUnder(P("data", "artifacts"), P("data")));
        Assert.False(PathGuard.IsUnder(P("data", "artifacts"), P("elsewhere", "a.txt")));
    }

    [Fact]
    public void FilesystemRoot_ContainsEverythingOnThatVolume()
    {
        Assert.True(PathGuard.IsUnder(Top, P("data", "a.txt")));
    }

    [Fact]
    public void CaseRule_FollowsThePlatform()
    {
        var upper = P("DATA", "Artifacts", "a.txt");
        var inside = PathGuard.IsUnder(P("data", "artifacts"), upper);
        if (OperatingSystem.IsLinux()) Assert.False(inside); // different folders on a case-sensitive file system
        else Assert.True(inside);                              // Windows and macOS fold case
    }

    [Fact]
    public void BlankOrInvalid_IsNotInside()
    {
        Assert.False(PathGuard.IsUnder("", P("a")));
        Assert.False(PathGuard.IsUnder(P("a"), " "));
        Assert.False(PathGuard.IsUnder(P("a"), "bad\0path"));
    }
}
