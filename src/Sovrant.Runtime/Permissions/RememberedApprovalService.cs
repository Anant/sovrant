using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Session;

namespace Sovrant.Runtime.Permissions;

/// <summary>One line under <b>Remembered approvals</b> in Settings.</summary>
/// <param name="Id">Names it when revoking.</param>
/// <param name="Kind">A folder or a command.</param>
/// <param name="Value">The folder or the command.</param>
/// <param name="Holds">Where or how long it holds, for people.</param>
public sealed record RememberedApprovalItem(string Id, RememberedApprovalKind Kind, string Value, string Holds);

/// <summary>Lists and revokes what a person asked Sovrant to remember (Phase 161, part C).</summary>
public interface IRememberedApprovalService
{
    /// <summary>What still holds for this person, oldest first.</summary>
    Task<IReadOnlyList<RememberedApprovalItem>> ListAsync(string userId, CancellationToken ct = default);

    /// <summary>Forgets one approval, so Sovrant asks again.</summary>
    Task RevokeAsync(string userId, string approvalId, CancellationToken ct = default);

    /// <summary>How many commands people have allowed right now, for Governance.</summary>
    Task<int> CountCommandsAsync(CancellationToken ct = default);
}

internal sealed class RememberedApprovalService(
    IRememberedApprovalStore approvals, ISessionStore sessions, IFolderService folders, TimeProvider? time = null) : IRememberedApprovalService
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<IReadOnlyList<RememberedApprovalItem>> ListAsync(string userId, CancellationToken ct = default)
    {
        var items = new List<RememberedApprovalItem>();
        foreach (var approval in await approvals.ListAsync(userId, ct: ct).ConfigureAwait(false))
        {
            // Where only an admin controls folders, a folder someone allowed earlier no longer counts (Phase 167).
            if (folders is { ServerManaged: true } && approval.Kind == RememberedApprovalKind.Folder)
                continue;
            var title = approval.SessionId is { } id ? await sessions.GetTitleAsync(id, ct).ConfigureAwait(false) : null;
            items.Add(new(approval.Id, approval.Kind, approval.Value, Describe(approval, title)));
        }

        return items;
    }

    public async Task RevokeAsync(string userId, string approvalId, CancellationToken ct = default)
    {
        var approval = (await approvals.ListAsync(userId, ct: ct).ConfigureAwait(false)).FirstOrDefault(a => a.Id == approvalId);
        // Through the folder service, so an open chat's Folders chip follows.
        if (approval is { Kind: RememberedApprovalKind.Folder, SessionId: { } sessionId })
            await folders.RemoveForChatAsync(userId, sessionId, approval.Value, ct).ConfigureAwait(false);
        else
            await approvals.RevokeAsync(userId, approvalId, ct).ConfigureAwait(false);
    }

    public Task<int> CountCommandsAsync(CancellationToken ct = default) => approvals.CountAsync(RememberedApprovalKind.Command, ct);

    private string Describe(RememberedApproval approval, string? title)
    {
        if (approval.ExpiresAt is { } end)
        {
            var minutes = Math.Max(1, (int)Math.Ceiling((end - _time.GetUtcNow()).TotalMinutes));
            return $"All your chats, {minutes} min left";
        }

        return string.IsNullOrWhiteSpace(title) ? "One chat" : $"Chat: {title}";
    }
}
