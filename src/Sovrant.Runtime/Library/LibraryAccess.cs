using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Library;

/// <summary>Phase 169 - who sees, adds and changes Library items. Every screen, route and tool goes through these.</summary>
public static class LibraryAccess
{
    public static bool CanSee(LibraryViewer viewer, LibraryItem item)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(item);
        if (!string.Equals(item.WorkspaceId, viewer.WorkspaceId, StringComparison.Ordinal))
            return false;
        return item.Scope switch
        {
            LibraryScope.Team => true,
            LibraryScope.Project => item.ProjectId is not null && viewer.Projects.ContainsKey(item.ProjectId),
            _ => string.Equals(item.OwnerUserId, viewer.UserId, StringComparison.Ordinal),
        };
    }

    /// <summary>Whether they can add an item with this audience (or change one into it).</summary>
    public static bool CanAdd(LibraryViewer viewer, LibraryScope scope, string? projectId)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (viewer.Role == WorkspaceRole.Viewer)
            return false;
        return scope switch
        {
            LibraryScope.Team => viewer.Role.IsAtLeast(WorkspaceRole.Admin),
            LibraryScope.Project => projectId is not null && viewer.Projects.TryGetValue(projectId, out var canAdd) && canAdd,
            _ => true,
        };
    }

    public static bool CanManage(LibraryViewer viewer, LibraryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return CanSee(viewer, item) && CanAdd(viewer, item.Scope, item.ProjectId);
    }

    /// <summary>
    /// What a chat searches: team items, its own project's items, and the person's own only while the chat is Private,
    /// so a shared chat never carries something its readers couldn't open.
    /// </summary>
    public static LibraryFilter For(LibraryChat chat)
    {
        ArgumentNullException.ThrowIfNull(chat);
        return new LibraryFilter(chat.WorkspaceId, chat.ProjectId, chat.IsPrivate ? chat.UserId : null);
    }
}
