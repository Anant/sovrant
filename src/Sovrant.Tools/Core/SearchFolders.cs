using System.Collections.Concurrent;

namespace Sovrant.Tools.Core;

/// <summary>Folders that file searches leave out: version control data, downloaded packages and build output.</summary>
internal static class SearchFolders
{
    private static readonly HashSet<string> s_always = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", ".vs", ".venv", "__pycache__",
    };

    /// <summary>
    /// A filter for paths relative to <paramref name="root"/>. A folder the pattern names is searched after all.
    /// "bin" and "obj" are left out only beside a .NET project file; elsewhere "bin" often holds real scripts.
    /// </summary>
    public static Func<string, bool> Filter(string root, string pattern)
    {
        var named = pattern.Split('/', '\\').ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dotnetProjects = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);

        return relativePath =>
        {
            var parts = relativePath.Split('/', '\\');
            for (var i = 0; i < parts.Length - 1; i++)
            {
                if (named.Contains(parts[i])) continue;
                if (s_always.Contains(parts[i])) return false;

                if (parts[i] is "bin" or "obj"
                    && dotnetProjects.GetOrAdd(Path.Combine([root, .. parts[..i]]), HasDotnetProject))
                    return false;
            }

            return true;
        };
    }

    private static bool HasDotnetProject(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*.*proj").Any();
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
