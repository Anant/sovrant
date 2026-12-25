namespace Sovrant.Runtime.Folders;

/// <summary>The folders on disk that projects, people and single conversations allow (Phase 161, part A).</summary>
/// <remarks>
/// Methods that add a folder return why it was refused, or null when it was added. Callers check that
/// the person may edit the project (its Lead); this service checks the folder.
/// </remarks>
public interface IFolderService
{
    /// <summary>Raised after any list changed, so open screens can read theirs again.</summary>
    event EventHandler? Changed;

    /// <summary>
    /// Whether only an admin controls folders, because tools run on a shared server (Phase 167). Every
    /// method that changes a folder then refuses, and no one is asked to allow one.
    /// </summary>
    bool ServerManaged => false;

    /// <summary>Marks a reply as running, so the folders it changes are held until it ends (Phase 167).</summary>
    IDisposable? BeginReply(string? sessionId) => null;

    /// <summary>False when another conversation's reply is changing this folder.</summary>
    bool TryHold(string sessionId, string folder) => true;

    /// <summary>A list a project or person set themselves, also when a shared server no longer applies it.</summary>
    Task<IReadOnlyList<string>> GetOwnListAsync(FolderOwner owner, string ownerId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>Keeps only what an admin has not dealt with yet of such a list.</summary>
    Task DismissOwnListAsync(FolderOwner owner, string ownerId, IReadOnlyList<string> keep, CancellationToken ct = default) =>
        Task.CompletedTask;

    /// <summary>What applies in a conversation. Without <paramref name="userId"/>, the conversation's owner counts.</summary>
    Task<ChatFolders> GetForChatAsync(string? userId, string? sessionId, CancellationToken ct = default);

    /// <summary>A project's or a person's list. <paramref name="ownerId"/> is the project or user id.</summary>
    Task<ChatFolders> GetAsync(FolderOwner owner, string ownerId, CancellationToken ct = default);

    /// <summary>Adds a folder to a list. The first one becomes <b>Save here</b>.</summary>
    Task<string?> AddAsync(FolderOwner owner, string ownerId, string folder, CancellationToken ct = default);

    /// <summary>Replaces a list. Nothing is saved when any folder is refused.</summary>
    Task<string?> SetAsync(FolderOwner owner, string ownerId, IReadOnlyList<string> folders, string? saveHere, CancellationToken ct = default);

    /// <summary>Removes a folder from a list. Sovrant asks again before using it.</summary>
    Task RemoveAsync(FolderOwner owner, string ownerId, string folder, CancellationToken ct = default);

    /// <summary>Chooses where new files go. The folder must be on the list.</summary>
    Task<string?> SetSaveHereAsync(FolderOwner owner, string ownerId, string folder, CancellationToken ct = default);

    /// <summary>Allows a folder for one conversation.</summary>
    Task<string?> AddForChatAsync(string userId, string sessionId, string folder, CancellationToken ct = default);

    /// <summary>Stops allowing a folder for one conversation.</summary>
    Task RemoveForChatAsync(string userId, string sessionId, string folder, CancellationToken ct = default);

    /// <summary>
    /// Whether this person may change the list that applies: the project's Lead, or anyone for their own.
    /// Nobody, on a shared server, where folders are set in Governance.
    /// </summary>
    Task<bool> CanEditAsync(FolderOwner owner, string ownerId, string userId, CancellationToken ct = default);

    /// <summary>Why a folder cannot be chosen, or null. System folders and folders outside the admin limit are refused.</summary>
    Task<string?> GetProblemAsync(string folder, CancellationToken ct = default);

    /// <summary>A folder in Documents to offer instead, or null when the admin limit rules it out.</summary>
    Task<string?> SuggestAsync(string? projectName = null, CancellationToken ct = default);

    /// <summary>What the admin limit means for the person, as a sentence, or null when there is none.</summary>
    Task<string?> DescribeAdminLimitAsync(CancellationToken ct = default);
}
