using System.Text;
using System.Text.RegularExpressions;

namespace Sovrant.Runtime.Governance;

/// <summary>
/// One location: <c>*</c> stands for one level, <c>**</c> for everything inside. A plain folder
/// includes what is in it.
/// </summary>
internal sealed class FolderLocation
{
    private readonly Regex? _asWritten;
    private readonly Regex? _linksFollowed;

    internal FolderLocation(string name)
    {
        Name = name;
        var parts = SplitFixedPart(name, out var rest);
        if (FolderPath.Normalize(parts) is not { } folder)
            return; // Validate() refuses these; one that got in anyway matches nothing.

        _asWritten = ToRegex(folder, rest);
        if (FolderPath.FollowLinks(folder) is { } real && real != folder)
            _linksFollowed = ToRegex(real, rest);
    }

    internal string Name { get; }

    internal bool Contains(string normalized) =>
        _asWritten?.IsMatch(normalized) == true || _linksFollowed?.IsMatch(normalized) == true;

    // The part before the first wildcard is a real folder; only that part can hold links or "..".
    private static string SplitFixedPart(string name, out string[] rest)
    {
        var text = name.Trim();
        var separators = OperatingSystem.IsWindows() || FolderPath.HasDrive(text) ? new[] { '/', '\\' } : ['/'];
        var wildcard = text.IndexOf('*', StringComparison.Ordinal);
        if (wildcard < 0)
        {
            rest = [];
            return text;
        }

        var cut = text.LastIndexOfAny(separators, wildcard) + 1;
        rest = text[cut..].Split(separators, StringSplitOptions.RemoveEmptyEntries);
        return text[..cut];
    }

    private static Regex ToRegex(string folder, string[] rest)
    {
        var pattern = new StringBuilder("^").Append(Regex.Escape(folder));
        foreach (var part in rest)
        {
            if (part == "**")
                pattern.Append("(?:/.*)?");
            else
                pattern.Append('/').Append(Regex.Escape(part).Replace(@"\*", "[^/]*", StringComparison.Ordinal));
        }

        if (rest.Length == 0 || !rest[^1].Contains('*', StringComparison.Ordinal))
            pattern.Append("(?:/.*)?");
        pattern.Append(@"\z");

        var options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant | RegexOptions.Singleline;
        return new Regex(pattern.ToString(), FolderPath.IgnoresCase(folder) ? options | RegexOptions.IgnoreCase : options);
    }
}
