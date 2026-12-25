using Sovrant.Runtime.Governance;

namespace Sovrant.Runtime.Folders;

/// <summary>Questions about an admin's code folders on a shared server (Phase 167).</summary>
public static class CodeFolders
{
    /// <summary>The real folder a location starts at: the location itself, without anything from the first <c>*</c>.</summary>
    public static string Root(string location)
    {
        ArgumentNullException.ThrowIfNull(location);
        var text = location.Trim();
        var wildcard = text.IndexOf('*', StringComparison.Ordinal);
        if (wildcard < 0)
            return text;

        var cut = text.LastIndexOfAny(['/', '\\'], wildcard);
        // Keep the slash of a root such as "/" or "C:\".
        return cut <= 0 || text[cut - 1] == ':' ? text[..(cut + 1)] : text[..cut];
    }

    /// <summary>Whether a folder is one of these locations or inside one.</summary>
    public static bool IsInside(IEnumerable<string> locations, string folder)
    {
        ArgumentNullException.ThrowIfNull(locations);
        ArgumentNullException.ThrowIfNull(folder);
        return FolderPath.Normalize(folder) is { } text && FolderPath.FollowLinks(text) is { } target
            && locations.Any(l => new FolderLocation(l).Contains(target));
    }

    /// <summary>Whether this folder, or one above it, is a Git checkout. Null when the folder is not there.</summary>
    public static bool? IsGitCheckout(string location)
    {
        var root = Root(location);
        if (!Directory.Exists(root))
            return null;

        for (var folder = new DirectoryInfo(root); folder is not null; folder = folder.Parent)
        {
            var git = Path.Combine(folder.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return true;
        }

        return false;
    }
}
