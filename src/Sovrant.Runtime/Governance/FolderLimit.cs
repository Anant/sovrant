using System.Text;
using System.Text.RegularExpressions;

namespace Sovrant.Runtime.Governance;

/// <summary>
/// Where Sovrant may go on disk: the admin's allowed and blocked locations, and the system folders that are
/// refused unless an admin allows them. Built once per <see cref="GovernanceConfig"/>.
/// </summary>
internal sealed class FolderLimit
{
    private readonly List<Location> _allowed;
    private readonly List<Location> _blocked;
    private readonly List<Location> _systemExceptions;

    private FolderLimit(GovernanceConfig config)
    {
        _allowed = [.. config.HasFolderLimit ? config.AllowedLocations.Select(l => new Location(l)) : []];
        _blocked = [.. config.HasFolderLimit ? config.BlockedLocations.Select(l => new Location(l)) : []];
        _systemExceptions = [.. config.AllowedSystemFolders.Select(l => new Location(l))];
    }

    internal static FolderLimit From(GovernanceConfig config) => new(config);

    /// <summary>Whether an admin set any location. Without one, only saving into system folders is refused.</summary>
    internal bool IsSet => _allowed.Count > 0 || _blocked.Count > 0;

    /// <summary>
    /// Checks one path. With no allowed locations, reading a system folder is still possible: programs and
    /// agents look things up there all the time, and nothing changed for installs that set no limit.
    /// </summary>
    internal FolderCheck Check(string path, bool writes)
    {
        var text = FolderPath.Normalize(path);
        var target = text is null ? null : FolderPath.FollowLinks(text);
        if (text is null || target is null)
        {
            return IsSet || writes
                ? new(path, FolderOutcome.NotAllowed, "the path cannot be followed to a real place")
                : new(path, FolderOutcome.Allowed, "no admin limit is set");
        }

        // Where the path points decides. The path as written can only make the answer stricter.
        if (_blocked.Find(l => l.Contains(target) || l.Contains(text)) is { } blocked)
            return new(path, FolderOutcome.Blocked, $"inside the blocked location {blocked.Name}");

        if (SystemFolders.Contains(AsAbsolute(target)) || SystemFolders.Contains(AsAbsolute(text)))
        {
            if (_systemExceptions.Exists(l => l.Contains(target)))
                return new(path, FolderOutcome.Allowed, "a system folder that an admin allowed");
            if (writes || _allowed.Count > 0)
                return new(path, FolderOutcome.SystemFolder, "a system folder, which an admin has to allow");
        }

        if (_allowed.Count == 0)
            return new(path, FolderOutcome.Allowed, IsSet ? "not in a blocked location" : "no admin limit is set");

        return _allowed.Find(l => l.Contains(target)) is { } allowed
            ? new(path, FolderOutcome.Allowed, $"inside {allowed.Name}")
            : new(path, FolderOutcome.NotAllowed, "outside every allowed location");
    }

    private static string AsAbsolute(string normalized) => normalized.Length == 0 ? "/" : normalized;

    /// <summary>
    /// One location: <c>*</c> stands for one level, <c>**</c> for everything inside. A plain folder
    /// includes what is in it.
    /// </summary>
    private sealed class Location
    {
        private readonly Regex? _asWritten;
        private readonly Regex? _linksFollowed;

        internal Location(string name)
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
}
