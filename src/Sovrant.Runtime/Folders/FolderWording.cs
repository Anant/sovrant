using Sovrant.Runtime.Governance;

namespace Sovrant.Runtime.Folders;

/// <summary>Sentences about folders on disk that Web and Desktop share.</summary>
public static class FolderWording
{
    /// <summary>Tells folders on disk apart from Sovrant's own folders.</summary>
    /// <param name="onServer">Whether the tools run on a shared server instead of the person's own computer.</param>
    public static string NotSovrantFolders(bool onServer) =>
        (onServer ? "These are places on the Sovrant server, not on your own computer. " : "These are places on this computer. ")
        + "The folders in the left rail are Sovrant's own way of filing conversations and are not affected.";

    /// <summary>What the admin limit means for the person, or null when there is none.</summary>
    public static string? AdminLimit(GovernanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (!config.HasFolderLimit)
            return null;
        return config.AllowedLocations.Count > 0
            ? $"Your admin limits Sovrant to {string.Join(", ", config.AllowedLocations)}, so nothing outside can be added."
            : "Your admin has blocked some places, which cannot be added.";
    }

    /// <summary>The text on the chat header's chip.</summary>
    public static string Chip(ChatFolders folders, bool serverManaged = false)
    {
        ArgumentNullException.ThrowIfNull(folders);
        if (serverManaged)
            return folders.All.Count == 0 ? "Task files" : $"Folders: {folders.All.Count}";
        return !folders.AsksFirst ? "Folders: any"
            : folders.All.Count == 0 ? "Folders: ask"
            : $"Folders: {folders.All.Count}";
    }

    /// <summary>What the chip's popover says about where new files go, when no folder is chosen for them.</summary>
    public static string NoSaveFolder(ChatFolders folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return folders.AsksFirst
            ? "No save folder yet. Sovrant will ask where to save the first new file."
            : "No folders are chosen, so Sovrant may use any folder except the ones the system needs. Add one to limit this chat to it.";
    }

    private const string Busy = "Folder in use: another chat is changing files in '";

    /// <summary>What a tool is told when another conversation is changing the folder (Phase 167).</summary>
    public static string FolderBusy(string folder) =>
        $"{Busy}{folder}'. You can read it but not change it. Tell the person, show the change you would make, "
        + "and ask them to try again when the folder is free.";

    /// <summary>The folder named by <see cref="FolderBusy"/> in a tool's result, or null.</summary>
    public static string? BusyFolder(string result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var start = result.IndexOf(Busy, StringComparison.Ordinal);
        if (start < 0)
            return null;
        start += Busy.Length;
        var end = result.IndexOf("'. You can read it", start, StringComparison.Ordinal);
        return end < 0 ? null : result[start..end];
    }

    /// <summary>A folder's own name, which is all that is shown to people on a shared server.</summary>
    public static string ShortName(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var name = folder.TrimEnd('/', '\\');
        var cut = name.LastIndexOfAny(['/', '\\']);
        return cut < 0 || cut == name.Length - 1 ? folder : name[(cut + 1)..];
    }

    /// <summary>What the approval card asks for.</summary>
    public static string Wants(FolderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Command is not null ? "Sovrant wants to run a command that uses"
            : request.Writes ? "Sovrant wants to write to" : "Sovrant wants to read";
    }
}
