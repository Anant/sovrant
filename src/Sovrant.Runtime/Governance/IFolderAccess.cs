using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Governance;

/// <summary>Lets search tools leave out files the folder rules do not allow.</summary>
public interface IFolderAccess
{
    /// <summary>Whether a tool may read the file or folder at <paramref name="path"/>.</summary>
    bool CanRead(string path);
}

/// <summary><see cref="IFolderAccess"/> over the current <see cref="GovernanceConfig"/>.</summary>
internal sealed class GovernanceFolderAccess(ILiveSettings<GovernanceConfig> settings) : IFolderAccess
{
    // Kept with the config it was built from, so a changed limit applies to the next file.
    private (GovernanceConfig Config, FolderLimit Limit)? _current;

    public bool CanRead(string path)
    {
        if (FolderScope.Current is { } scope && !scope.Contains(path))
            return false;

        var config = settings.Current;
        var current = _current;
        if (current is null || !ReferenceEquals(current.Value.Config, config))
            _current = current = (config, FolderLimit.From(config));

        var limit = current.Value.Limit;
        return !limit.IsSet || limit.Check(path, writes: false).Outcome == FolderOutcome.Allowed;
    }
}
