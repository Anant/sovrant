namespace Sovrant.Runtime.Governance;

/// <summary>
/// Recognises folders the operating system needs, on Linux, macOS and Windows. Works on the text of
/// a path only: it never touches the disk, so it can judge a command written for another machine.
/// </summary>
internal static class SystemFolders
{
    // The folder and everything in it.
    private static readonly string[] Trees =
    [
        "/bin", "/sbin", "/lib", "/lib32", "/lib64", "/boot", "/dev", "/proc", "/sys", "/etc", "/usr", "/system",
        "?:/windows", "?:/program files", "?:/program files (x86)", "?:/recovery", "?:/boot", "?:/system volume information",
    ];

    // Only the folder itself: what people and apps keep inside is theirs to remove.
    private static readonly string[] FoldersOnly =
    [
        "/", "/home", "/root", "/var", "/var/lib", "/var/log", "/opt", "/srv", "/mnt", "/media", "/run",
        "/users", "/applications", "/library", "/volumes", "/private",
        "?:", "?:/users", "?:/programdata",
    ];

    // Inside a system tree, but meant for people's own files.
    private static readonly string[] OpenInside = ["/usr/local", "/usr/src", "/dev/shm"];

    private static readonly (string Variable, string Path)[] Variables =
    [
        ("%systemroot%", "c:/windows"), ("$env:systemroot", "c:/windows"),
        ("%windir%", "c:/windows"), ("$env:windir", "c:/windows"),
        ("%programfiles%", "c:/program files"), ("$env:programfiles", "c:/program files"),
        ("%programdata%", "c:/programdata"), ("$env:programdata", "c:/programdata"),
        ("%systemdrive%", "c:"), ("$env:systemdrive", "c:"),
    ];

    /// <summary>
    /// Whether deleting <paramref name="path"/> with everything in it would remove a system folder
    /// or part of one. Deleting <c>folder/*</c> counts as deleting the folder.
    /// </summary>
    internal static bool Contains(string path)
    {
        var folder = Normalize(path);
        if (folder is null)
            return false;

        return FoldersOnly.Any(f => Matches(folder, f))
            || (Trees.Any(t => IsInside(folder, t)) && !OpenInside.Any(o => folder.StartsWith(o + "/", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>With forward slashes, and <c>.</c> and <c>..</c> resolved. Null when not absolute.</summary>
    private static string? Normalize(string path)
    {
        var text = path.Trim().Replace('\\', '/');
        foreach (var (variable, value) in Variables)
        {
            if (text.StartsWith(variable, StringComparison.OrdinalIgnoreCase) &&
                (text.Length == variable.Length || text[variable.Length] == '/'))
                text = value + text[variable.Length..];
        }

        var isWindows = HasDrive(text);
        if (!isWindows && !text.StartsWith('/', StringComparison.Ordinal))
            return null;

        var parts = new List<string>();
        foreach (var part in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (parts.Count > (isWindows ? 1 : 0))
                    parts.RemoveAt(parts.Count - 1);
            }
            else if (part != ".")
            {
                parts.Add(part);
            }
        }

        if (parts.Count > 0 && parts[^1] is "*" or "*.*")
            parts.RemoveAt(parts.Count - 1);

        // Unix shells on Windows write C:\ as /c, /mnt/c or /cygdrive/c.
        if (!isWindows)
        {
            var drive = parts.Count > 1 && (IsNamed(parts[0], "mnt") || IsNamed(parts[0], "cygdrive")) ? 1 : 0;
            if (parts.Count > drive && parts[drive].Length == 1 && char.IsAsciiLetter(parts[drive][0]))
                return string.Join('/', parts.Skip(drive + 1).Prepend(parts[drive] + ":"));

            // macOS keeps the real /etc and /var under /private.
            if (parts.Count > 1 && IsNamed(parts[0], "private") && (IsNamed(parts[1], "etc") || IsNamed(parts[1], "var")))
                parts.RemoveAt(0);
        }

        return isWindows ? string.Join('/', parts) : "/" + string.Join('/', parts);
    }

    private static bool HasDrive(string text) =>
        text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':' && (text.Length == 2 || text[2] == '/');

    // "?" in a list stands for any drive letter.
    private static bool Matches(string folder, string listed) =>
        listed[0] == '?'
            ? folder.Length > 1 && folder[1] == ':' && folder.AsSpan(1).Equals(listed.AsSpan(1), StringComparison.OrdinalIgnoreCase)
            : IsNamed(folder, listed);

    private static bool IsNamed(string text, string name) => text.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static bool IsInside(string folder, string tree) =>
        folder.Length > tree.Length && folder[tree.Length] == '/' ? Matches(folder[..tree.Length], tree) : Matches(folder, tree);
}
