using Sovrant.Runtime.Skills;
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
    /// <summary>Whether a team skill is one of the viewer's: theirs, their project's or their team's.</summary>
    public static bool InAudience(LibraryViewer viewer, TeamSkill skill)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(skill);
        return skill.WorkspaceId == viewer.WorkspaceId && skill.Scope switch
        {
            LibraryScope.Team => true,
            LibraryScope.Project => skill.ProjectId is not null && viewer.Projects.ContainsKey(skill.ProjectId),
            _ => skill.OwnerUserId == viewer.UserId,
        };
    }

    public static bool CanManage(LibraryViewer viewer, TeamSkill skill) =>
        InAudience(viewer, skill) && CanAdd(viewer, skill.Scope, skill.ProjectId);

    /// <summary>A script runs on the host, so on a shared one only its admins decide.</summary>
    public static bool CanAllowScripts(LibraryViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        return viewer.ServerAdmin ?? viewer.Role.IsAtLeast(WorkspaceRole.Admin);
    }

    public static LibraryFilter For(LibraryChat chat)
    {
        ArgumentNullException.ThrowIfNull(chat);
        return new LibraryFilter(chat.WorkspaceId, chat.ProjectId, chat.IsPrivate ? chat.UserId : null);
    }
}
