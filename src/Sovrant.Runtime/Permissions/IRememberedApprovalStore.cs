namespace Sovrant.Runtime.Permissions;

/// <summary>What a remembered approval is about.</summary>
public enum RememberedApprovalKind
{
    /// <summary>A folder on disk that a chat may use.</summary>
    Folder,

    /// <summary>A command that runs without asking again.</summary>
    Command,
}

/// <summary>Something a person allowed for a chat or for a while.</summary>
public sealed record RememberedApproval(
    string Id, string UserId, string? SessionId, RememberedApprovalKind Kind, string Value, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt);

/// <summary>Keeps the approvals people asked Sovrant to remember. Expired ones are never returned.</summary>
public interface IRememberedApprovalStore
{
    /// <summary>Remembers <paramref name="value"/>. Allowing the same thing again renews it.</summary>
    Task AddAsync(string userId, string? sessionId, RememberedApprovalKind kind, string value, TimeSpan? lifetime = null, CancellationToken ct = default);

    /// <summary>The person's approvals that still hold: for one conversation when <paramref name="sessionId"/> is given, else all.</summary>
    Task<IReadOnlyList<RememberedApproval>> ListAsync(string userId, string? sessionId = null, CancellationToken ct = default);

    /// <summary>How many approvals of this kind hold right now, for everyone together.</summary>
    Task<int> CountAsync(RememberedApprovalKind kind, CancellationToken ct = default);

    /// <summary>Forgets one approval. False when this person has no such approval.</summary>
    Task<bool> RevokeAsync(string userId, string approvalId, CancellationToken ct = default);
}
