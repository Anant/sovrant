namespace Sovrant.Runtime.Config;

/// <summary>
/// How a file or folder path is shown to a person (Diagnostics and similar screens). Paths come from environment variables, `.env`
/// files and defaults, so one screen could mix <c>C:/Users/me/data</c> with <c>C:\Users\me\.sovrant\logs</c>, show a relative path
/// or a <c>~</c>. This turns each into one absolute path with the separators of the operating system it is running on, so a Windows
/// machine shows backslashes and Linux or macOS shows forward slashes. It never touches the disk and never changes the stored value.
/// </summary>
public static class DisplayPath
{
    /// <summary>
    /// Returns <paramref name="path"/> as an absolute path with the current platform's separators, with <c>~</c> expanded to the home
    /// folder and any <c>.</c> or <c>..</c> segments resolved. A blank value returns an empty string; a value that is not a valid path is returned as typed.
    /// </summary>
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var value = path.Trim();

        if (value == "~" || value.StartsWith("~/", StringComparison.Ordinal) || value.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home))
                value = value.Length == 1 ? home : Path.Combine(home, value[2..]);
        }

        try
        {
            var full = Path.GetFullPath(value);
            // Keep a root such as "C:\" or "/" intact; strip any other trailing separator so "…\data\" and "…\data" read the same.
            var root = Path.GetPathRoot(full);
            return full.Length > (root?.Length ?? 0) ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return value;
        }
    }
}
