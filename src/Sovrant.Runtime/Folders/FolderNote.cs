using System.Text;

namespace Sovrant.Runtime.Folders;

/// <summary>Tells the agent which folders on disk it may use, and where new files go.</summary>
internal static class FolderNote
{
    internal static string For(ChatFolders folders, bool serverManaged = false)
    {
        if (!folders.AsksFirst)
            return string.Empty;

        var note = new StringBuilder("\n\n# Folders on disk\n");
        if (serverManaged)
            return note.Append(ForServer(folders)).ToString();

        if (folders.All.Count == 0)
        {
            note.Append("No folder on disk is allowed in this conversation yet. When a tool needs one, or a new file needs a place, ")
                .Append("Sovrant asks the user. Call the tool; do not ask for permission in text first.");
            return note.ToString();
        }

        note.Append("File and shell tools may use these folders and what is in them:\n");
        foreach (var folder in folders.All)
            note.Append("- ").Append(folder).Append('\n');
        if (folders.SaveHere is { } saveHere)
        {
            note.Append("When the user wants a new file on disk, create it in ").Append(saveHere)
                .Append(", with its full path, unless they name another place. ");
        }

        return note.Append("For any other folder, Sovrant asks the user first.").ToString();
    }

    private static string ForServer(ChatFolders folders)
    {
        const string AdminOnly = "Only an admin can change which folders are used; do not ask the user to allow one.";
        if (folders.All.Count == 0)
            return "This conversation has no folder on this server. Create new documents and code as artifacts. " + AdminOnly;

        var note = new StringBuilder("File and shell tools may use these folders and what is in them:\n");
        foreach (var folder in folders.All)
            note.Append("- ").Append(folder).Append('\n');
        if (folders.SaveHere is { } saveHere)
            note.Append("When the user wants a new file on disk, create it in ").Append(saveHere).Append(", with its full path. ");
        else
            note.Append("Create new documents as artifacts. ");
        return note.Append(AdminOnly).ToString();
    }
}
