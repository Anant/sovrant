using Sovrant.Runtime.Config;

namespace Sovrant.Runtime.Governance;

/// <summary>Brings paths into one form, so that <c>..</c>, links and drive-letter case cannot hide where they lead.</summary>
internal static class FolderPath
{
    private const int MaxLinks = 40;

    /// <summary>Whether the path starts at a root, a drive or the home folder. Accepts paths of another operating system.</summary>
    internal static bool IsAbsolute(string path) =>
        path.StartsWith('/', StringComparison.Ordinal) || path.StartsWith(@"\\", StringComparison.Ordinal) || HasDrive(path) || IsHome(path);

    /// <summary>
    /// The absolute path with forward slashes, no <c>..</c> and no trailing slash (the root is empty).
    /// Links are not followed. Null when the text cannot be a path.
    /// </summary>
    internal static string? Normalize(string path)
    {
        path = ExpandHome(path.Trim());
        if (path.Length == 0)
            return null;

        // A Windows path judged on another system: only its text can be used.
        if (!OperatingSystem.IsWindows() && HasDrive(path))
            return ResolveDots(path.Replace('\\', '/'));

        try
        {
            return ToSlashes(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Follows every link in a normalized path, also when its last parts do not exist yet.
    /// Null when the links never end or cannot be read.
    /// </summary>
    internal static string? FollowLinks(string normalized)
    {
        if (!OperatingSystem.IsWindows() && HasDrive(normalized))
            return normalized;

        var full = normalized.Length == 0 ? "/" : HasDrive(normalized) && normalized.Length == 2 ? normalized + "/" : normalized;
        var current = Path.GetPathRoot(full) ?? string.Empty;
        var remaining = new Stack<string>(SplitParts(full[current.Length..]).Reverse());
        var links = 0;
        try
        {
            while (remaining.TryPop(out var part))
            {
                var next = Path.Combine(current, part);
                if (new FileInfo(next).LinkTarget is not { } target)
                {
                    current = next;
                    continue;
                }

                if (++links > MaxLinks)
                    return null;
                var resolved = Path.GetFullPath(target, current);
                current = Path.GetPathRoot(resolved) ?? string.Empty;
                foreach (var piece in SplitParts(resolved[current.Length..]).Reverse())
                    remaining.Push(piece);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }

        return ToSlashes(current);
    }

    /// <summary>How names compare here. Drive paths always ignore case.</summary>
    internal static bool IgnoresCase(string normalized) =>
        HasDrive(normalized) || PathGuard.Comparison == StringComparison.OrdinalIgnoreCase;

    internal static string ExpandHome(string path)
    {
        foreach (var name in HomeNames)
        {
            if (path.StartsWith(name, StringComparison.OrdinalIgnoreCase) &&
                (path.Length == name.Length || path[name.Length] is '/' or '\\'))
                return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[name.Length..];
        }

        return path;
    }

    internal static bool HasDrive(string path) =>
        path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && (path.Length == 2 || path[2] is '/' or '\\');

    private static readonly string[] HomeNames = ["~", "$HOME", "${HOME}", "%USERPROFILE%", "$env:USERPROFILE"];

    private static bool IsHome(string path) => !ReferenceEquals(ExpandHome(path), path);

    private static string[] SplitParts(string path) =>
        path.Split(OperatingSystem.IsWindows() ? ['/', '\\'] : ['/'], StringSplitOptions.RemoveEmptyEntries);

    private static string ToSlashes(string fullPath)
    {
        // On other systems a backslash is an ordinary character in a name.
        if (OperatingSystem.IsWindows())
        {
            fullPath = fullPath.Replace('\\', '/');
            if (fullPath.StartsWith("//?/", StringComparison.Ordinal) || fullPath.StartsWith("//./", StringComparison.Ordinal))
                fullPath = fullPath[4..];
        }

        return fullPath.TrimEnd('/');
    }

    private static string ResolveDots(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (parts.Count > 1)
                    parts.RemoveAt(parts.Count - 1);
            }
            else if (part != ".")
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }
}
