namespace Sovrant.Runtime.Folders;

/// <summary>Where a list of folders on disk is kept.</summary>
public enum FolderOwner
{
    /// <summary>A project's list, edited by its Lead.</summary>
    Project,

    /// <summary>A person's own list, for chats outside a project.</summary>
    Person,
}

/// <summary>The folders on disk Sovrant may use in one conversation.</summary>
/// <param name="Owner">Whose list applies: the project's, or the person's own.</param>
/// <param name="ProjectId">The project, when there is one.</param>
/// <param name="Listed">The folders on that list.</param>
/// <param name="AddedForChat">Folders allowed for this conversation only.</param>
/// <param name="SaveHere">Where new files go, when chosen. Always one of the listed folders.</param>
/// <param name="AsksFirst">Whether a folder that is not listed needs approval. False where nobody set anything, as before.</param>
public sealed record ChatFolders(
    FolderOwner Owner, string? ProjectId, IReadOnlyList<string> Listed, IReadOnlyList<string> AddedForChat, string? SaveHere, bool AsksFirst)
{
    /// <summary>Whose conversation it is, or null when nobody is signed in.</summary>
    public string? UserId { get; init; }

    /// <summary>Every folder this conversation may use.</summary>
    public IReadOnlyList<string> All => [.. Listed.Concat(AddedForChat).Distinct(StringComparer.Ordinal)];
}
