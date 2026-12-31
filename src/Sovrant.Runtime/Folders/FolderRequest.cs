using System.Text.Json.Serialization;

namespace Sovrant.Runtime.Folders;

/// <summary>What Sovrant asks the person about a folder on disk.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FolderQuestion>))]
public enum FolderQuestion
{
    /// <summary>A tool wants to use a folder that is not allowed yet.</summary>
    UseFolder,

    /// <summary>A new file has no place to go: no folder was chosen yet.</summary>
    WhereToSave,
}

/// <summary>A question about a folder on disk, shown as a card in the chat.</summary>
/// <param name="Question">What is asked.</param>
/// <param name="Path">The file or folder the tool named.</param>
/// <param name="Folder">The folder that would be allowed.</param>
/// <param name="Writes">Whether the tool would create or change something there.</param>
/// <param name="Command">The shell command that names the path, if it is one.</param>
/// <param name="ProjectName">The conversation's project, or null outside one.</param>
/// <param name="CanKeep">Whether this person may add the folder to the list that applies: the project's (its Lead) or their own.</param>
/// <param name="SuggestedFolder">For <see cref="FolderQuestion.WhereToSave"/>: a folder in Documents to offer.</param>
public sealed record FolderRequest(
    FolderQuestion Question, string Path, string Folder, bool Writes, string? Command, string? ProjectName, bool CanKeep, string? SuggestedFolder);

/// <summary>What the person chose.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FolderChoice>))]
public enum FolderChoice
{
    /// <summary>Not allowed; the tool does not run.</summary>
    Decline,

    /// <summary>Allowed in this conversation only.</summary>
    AllowForChat,

    /// <summary>Added to the list that applies: the project's, or the person's own outside a project.</summary>
    AllowAndKeep,
}

/// <summary>The answer to a <see cref="FolderRequest"/>.</summary>
/// <param name="Choice">What was chosen.</param>
/// <param name="Folder">For <see cref="FolderQuestion.WhereToSave"/>: the folder to save in.</param>
public sealed record FolderAnswer(FolderChoice Choice, string? Folder = null)
{
    /// <summary>The person said no, or there was nobody to ask.</summary>
    public static FolderAnswer Declined { get; } = new(FolderChoice.Decline);
}
