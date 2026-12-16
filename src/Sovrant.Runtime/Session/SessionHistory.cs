using Sovrant.Runtime.Paging;

namespace Sovrant.Runtime.Session;

/// <summary>
/// Phase 154 — the filters on the History page. Every field is optional; <c>null</c> means "any". The text search is
/// carried by the <see cref="PageRequest"/> so History pages and searches like every other Phase 153 list.
/// </summary>
/// <param name="Kind">A <see cref="SessionKind"/> value, or <c>null</c> for every kind.</param>
/// <param name="Status">A <see cref="SessionRunStatus"/> value, or <c>null</c>. Chats have no status, so a status filter hides them.</param>
/// <param name="ProjectId">A project id, <see cref="NoProject"/> for the built-in "No project" bucket, or <c>null</c> for every project.</param>
/// <param name="Since">Only sessions updated at or after this moment, or <c>null</c>.</param>
/// <param name="Shared">When set, the list is other people's public sessions in the viewer's workspaces instead of the caller's own (see <see cref="SessionSharedScope"/>).</param>
/// <param name="PersonUserId">Only this owner's sessions, or <c>null</c> for anyone. It narrows the other filters and never widens what the caller may see.</param>
public sealed record SessionHistoryFilter(string? Kind = null, string? Status = null, string? ProjectId = null, DateTimeOffset? Since = null, SessionSharedScope? Shared = null, string? PersonUserId = null)
{
    /// <summary><see cref="ProjectId"/> value that selects sessions filed in no project.</summary>
    public const string NoProject = "none";

    /// <summary>The same filter without its kind, used to count each kind for the chips.</summary>
    public SessionHistoryFilter WithoutKind() => this with { Kind = null };

    /// <summary>True when <paramref name="item"/> passes every filter (the in-memory twin of the SQL).</summary>
    public bool Matches(SessionListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Kind is not null && !string.Equals(item.Kind, Kind, StringComparison.OrdinalIgnoreCase)) return false;
        if (Shared is { } shared && !shared.Admits(item)) return false;
        if (PersonUserId is not null && !string.Equals(item.OwnerUserId, PersonUserId, StringComparison.Ordinal)) return false;
        if (Status is not null && !string.Equals(item.RunStatus, Status, StringComparison.OrdinalIgnoreCase)) return false;
        if (ProjectId is not null)
        {
            var none = string.Equals(ProjectId, NoProject, StringComparison.Ordinal);
            if (none ? item.ProjectId is not null : !string.Equals(item.ProjectId, ProjectId, StringComparison.Ordinal)) return false;
        }
        return Since is null || item.UpdatedAt >= Since;
    }
}

/// <summary>
/// Home &gt; Activity "Everyone's public" (Phase 154): other people's sessions the viewer may see. The rule is the one Activity has always
/// used: the session is public (not private) and sits in a workspace the viewer belongs to. Nobody's private session ever matches, so
/// there is nothing to mask here (the admin Command Center, Phase 155, has its own wider scope).
/// </summary>
/// <param name="ViewerUserId">The person looking; their own sessions are excluded (they are under "Mine").</param>
/// <param name="WorkspaceIds">The workspaces the viewer belongs to; a session in any other workspace, or in none, never matches.</param>
public sealed record SessionSharedScope(string ViewerUserId, IReadOnlyList<string> WorkspaceIds)
{
    /// <summary>True when <paramref name="item"/> is someone else's public session in one of the viewer's workspaces.</summary>
    public bool Admits(SessionListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return !item.IsPrivate
            && !string.Equals(item.OwnerUserId, ViewerUserId, StringComparison.Ordinal)
            && item.WorkspaceId is { Length: > 0 } ws
            && WorkspaceIds.Contains(ws, StringComparer.Ordinal);
    }
}

/// <summary>One page of History plus how many sessions of each kind match the other filters (for the kind chips).</summary>
/// <param name="Page">The sessions on this page and the total that match every filter.</param>
/// <param name="KindCounts">Matches per <see cref="SessionKind"/>, ignoring the kind filter itself; kinds with none are absent.</param>
/// <param name="Owners">With <see cref="SessionHistoryFilter.Shared"/>, everyone who has a session in that scope, whatever the other filters say (the Person filter's choices); otherwise <c>null</c>.</param>
public sealed record SessionHistoryPage(PagedResult<SessionListItem> Page, IReadOnlyDictionary<string, int> KindCounts, IReadOnlyList<string>? Owners = null)
{
    /// <summary>Every session that matches the non-kind filters.</summary>
    public int AllKinds => KindCounts.Values.Sum();
}
