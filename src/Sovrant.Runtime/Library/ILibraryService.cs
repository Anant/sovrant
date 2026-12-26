namespace Sovrant.Runtime.Library;

/// <summary>Who an item is for, as picked when adding or changing it.</summary>
public sealed record LibraryAudience(LibraryScope Scope, string? ProjectId = null)
{
    public static LibraryAudience JustMe { get; } = new(LibraryScope.Me);
}

/// <summary>Phase 169 - the Library with its permissions applied. Screens, routes and tools all use this.</summary>
public interface ILibraryService
{
    /// <summary>The extensions that can be uploaded.</summary>
    IReadOnlyCollection<string> Extensions { get; }

    /// <summary>The person as a viewer of the workspace's Library, or null when they aren't a member.</summary>
    Task<LibraryViewer?> ViewerAsync(string userId, string workspaceId, CancellationToken ct = default);

    Task<IReadOnlyList<LibraryItem>> ListAsync(LibraryViewer viewer, CancellationToken ct = default);

    Task<LibraryItem> AddDocumentAsync(LibraryViewer viewer, LibraryAudience audience, string fileName, byte[] content,
        string source = "upload", CancellationToken ct = default);

    Task<LibraryItem> AddPageAsync(LibraryViewer viewer, LibraryAudience audience, string name, string text,
        LibraryUse use = LibraryUse.Relevant, CancellationToken ct = default);

    /// <summary>Changes what is given; <paramref name="text"/> only applies to pages.</summary>
    Task<LibraryItem> UpdateAsync(LibraryViewer viewer, string itemId, string? name = null, LibraryAudience? audience = null,
        LibraryUse? use = null, string? text = null, CancellationToken ct = default);

    Task<LibraryItem> ReplaceAsync(LibraryViewer viewer, string itemId, string fileName, byte[] content, CancellationToken ct = default);

    Task RemoveAsync(LibraryViewer viewer, string itemId, CancellationToken ct = default);

    Task<string> GetTextAsync(LibraryViewer viewer, string itemId, CancellationToken ct = default);

    /// <summary>
    /// The chat or run that is reading. A saved conversation decides its own workspace, project and privacy;
    /// <paramref name="workspaceId"/> is for one that isn't filed yet. Null when the person isn't a member.
    /// </summary>
    Task<LibraryChat?> ChatAsync(string userId, string? sessionId, string? workspaceId, CancellationToken ct = default);

    Task<IReadOnlyList<LibraryHit>> SearchAsync(LibraryChat chat, string query, int limit = 8, CancellationToken ct = default);

    /// <summary>Passages of one item the chat may read, or null when it may not.</summary>
    Task<IReadOnlyList<LibraryHit>?> ReadAsync(LibraryChat chat, string itemId, int fromSeq, int count = 6, CancellationToken ct = default);

    /// <summary>What every message of this chat is told about the Library: the Always pages and the names of the rest.</summary>
    Task<string> NoteAsync(LibraryChat chat, CancellationToken ct = default);
}
