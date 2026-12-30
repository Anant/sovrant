namespace Sovrant.Runtime.Governance;

/// <summary>What the admin's folder rules say about a path.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<FolderOutcome>))]
public enum FolderOutcome
{
    /// <summary>Sovrant may use it.</summary>
    Allowed,

    /// <summary>Outside every allowed location.</summary>
    NotAllowed,

    /// <summary>Inside a blocked location.</summary>
    Blocked,

    /// <summary>A folder the operating system needs, which no admin has allowed.</summary>
    SystemFolder,
}

/// <summary>The answer to "Try a path".</summary>
/// <param name="Path">The path that was checked, as it was typed.</param>
/// <param name="Outcome">What the rules say.</param>
/// <param name="Reason">Why, in a few words.</param>
public sealed record FolderCheck(string Path, FolderOutcome Outcome, string Reason)
{
    /// <summary>The outcome in a word or two.</summary>
    public string Label => Outcome switch
    {
        FolderOutcome.Allowed => "Allowed",
        FolderOutcome.NotAllowed => "Not allowed",
        FolderOutcome.Blocked => "Blocked",
        _ => "Refused",
    };
}

/// <summary>The folder rules as the Governance screens show, validate and test them.</summary>
public static class FolderRules
{
    /// <summary>Says whether Sovrant could save something at <paramref name="path"/>. Changes nothing.</summary>
    public static FolderCheck Check(GovernanceConfig config, string path)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(path);
        return FolderLimit.From(config).Check(path, writes: true);
    }

    /// <summary>Why <paramref name="location"/> cannot be an allowed or blocked location, or null when it can.</summary>
    public static string? GetLocationProblem(string location)
    {
        ArgumentNullException.ThrowIfNull(location);
        return FolderPath.IsAbsolute(location.Trim())
            ? null
            : $"'{location}' is not a full path. Start it with a drive or a slash, for example C:\\Projects\\** or /srv/projects/**.";
    }

    /// <summary>Why <paramref name="folder"/> cannot be a system folder exception, or null when it can.</summary>
    public static string? GetSystemFolderProblem(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return GetLocationProblem(folder)
        ?? (folder.Contains('*', StringComparison.Ordinal) ? "Name one folder, without *."
            : !SystemFolders.Contains(folder) ? $"'{folder}' is not a system folder, so it needs no exception."
            : null);
    }
}
