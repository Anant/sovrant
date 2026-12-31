namespace Sovrant.Runtime.Config;

/// <summary>
/// Answers "is this path inside that folder?" for the checks that keep a request or a tool call within a root (the artifact store,
/// a run folder). Two things a plain <c>StartsWith</c> gets wrong: it has no separator boundary, so <c>/data/artifacts-other</c> counts as inside
/// <c>/data/artifacts</c>; and a case-insensitive prefix test is wrong on Linux, where <c>Artifacts</c> and <c>artifacts</c> are different folders.
/// </summary>
public static class PathGuard
{
    /// <summary>
    /// The comparison the file system itself uses: ordinal on Linux (and other case-sensitive systems), ignoring case on Windows and macOS,
    /// whose default volumes are case-insensitive.
    /// </summary>
    public static StringComparison Comparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// True when <paramref name="path"/> is <paramref name="root"/> itself or lies inside it. Both are resolved to absolute paths first
    /// (so <c>..</c> segments and mixed separators are settled), and the match must end at a separator.
    /// </summary>
    public static bool IsUnder(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(path)) return false;

        string fullRoot, fullPath;
        try
        {
            fullRoot = Path.GetFullPath(root);
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        var rootTrimmed = TrimTrailing(fullRoot);
        if (!fullPath.StartsWith(rootTrimmed, Comparison)) return false;
        if (fullPath.Length == rootTrimmed.Length) return true; // the root itself

        // A prefix that ends mid-name is a sibling ("artifacts-other"), not a child. A root such as "/" or "C:\" already ends in a separator.
        var next = fullPath[rootTrimmed.Length];
        return IsSeparator(next) || (rootTrimmed.Length > 0 && IsSeparator(rootTrimmed[^1]));
    }

    private static string TrimTrailing(string fullRoot)
    {
        var root = Path.GetPathRoot(fullRoot);
        return fullRoot.Length > (root?.Length ?? 0)
            ? fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : fullRoot; // keep "/" or "C:\" intact
    }

    private static bool IsSeparator(char c) => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;
}
