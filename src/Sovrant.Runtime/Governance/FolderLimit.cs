namespace Sovrant.Runtime.Governance;

/// <summary>
/// Where Sovrant may go on disk: the admin's allowed and blocked locations, and the system folders that are
/// refused unless an admin allows them. Built once per <see cref="GovernanceConfig"/>.
/// </summary>
internal sealed class FolderLimit
{
    private readonly List<FolderLocation> _allowed;
    private readonly List<FolderLocation> _blocked;
    private readonly List<FolderLocation> _systemExceptions;

    private FolderLimit(GovernanceConfig config)
    {
        _allowed = [.. config.HasFolderLimit ? config.AllowedLocations.Select(l => new FolderLocation(l)) : []];
        _blocked = [.. config.HasFolderLimit ? config.BlockedLocations.Select(l => new FolderLocation(l)) : []];
        _systemExceptions = [.. config.AllowedSystemFolders.Select(l => new FolderLocation(l))];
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
}
