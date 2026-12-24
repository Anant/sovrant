using System.Text;

namespace Sovrant.Runtime.Folders;

/// <summary>Tells the agent which folders on disk it may use, and where new files go.</summary>
internal static class FolderNote
{
    internal static string For(ChatFolders folders)
    {
        if (!folders.AsksFirst)
            return string.Empty;

        var note = new StringBuilder("\n\n# Folders on disk\n");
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
}
