using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Library;

/// <summary>Phase 169 - who can use a Library item.</summary>
public enum LibraryScope
{
    /// <summary>The person who added it, in their Private chats and runs.</summary>
    Me,

    /// <summary>Chats and runs of one project.</summary>
    Project,

    /// <summary>Everyone in the workspace.</summary>
    Team,
}

/// <summary>When agents use an item.</summary>
public enum LibraryUse
{
    /// <summary>Searched when it helps answer.</summary>
    Relevant,

    /// <summary>Sent with every message. Short pages only.</summary>
    Always,

    /// <summary>Kept, but not used.</summary>
    Off,
}

/// <summary>Where an item's text came from.</summary>
public enum LibraryKind
{
    Document,
    Page,
}

/// <summary>A document or page in the Library. <see cref="CharCount"/> of zero means no text could be read.</summary>
public sealed record LibraryItem(
    string ItemId,
    string WorkspaceId,
    string? ProjectId,
    string OwnerUserId,
    LibraryScope Scope,
    LibraryKind Kind,
    string Name,
    string? FileName,
    LibraryUse Use,
    string Source,
    int CharCount,
    int? PageCount,
    DateTimeOffset AddedAt,
    DateTimeOffset UpdatedAt)
{
    public bool Readable => CharCount > 0;
}

/// <summary>A stretch of an item's text and where it is in the document, such as "page 4".</summary>
public sealed record LibrarySection(string Location, string Text);

/// <summary>A passage a search found.</summary>
public sealed record LibraryHit(LibraryItem Item, int Seq, string Location, string Text);

/// <summary>Someone looking at, or managing, a workspace's Library.</summary>
/// <param name="Projects">The projects they can open in it, and whether they can add to each.</param>
/// <param name="ServerAdmin">
/// On a host that several people share (Web, Server), whether they are one of its admins. Null on Desktop and the
/// command line, where the workspace role decides.
/// </param>
public sealed record LibraryViewer(
    string UserId,
    string WorkspaceId,
    WorkspaceRole Role,
    IReadOnlyDictionary<string, bool> Projects,
    bool? ServerAdmin = null);

/// <summary>The chat or run that is reading. It only reads what everyone who can read the chat may see.</summary>
public sealed record LibraryChat(string UserId, string WorkspaceId, string? ProjectId, bool IsPrivate);

/// <summary>What a reading chat may search, ready for the store.</summary>
public sealed record LibraryFilter(string WorkspaceId, string? ProjectId, string? OwnerUserId);

/// <summary>Why the Library refused something; the message is for the person.</summary>
public sealed class LibraryException : Sovrant.Api.Errors.SovrantException
{
    public LibraryException() : this("The Library can't do that.") { }
    public LibraryException(string message) : base(message) { }
    public LibraryException(string message, Exception? inner) : base(message, inner) { }
}
