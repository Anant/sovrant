using Sovrant.Api.Errors;

namespace Sovrant.Runtime.Projects;

/// <summary>Why a project operation was refused (Phase 149).</summary>
public enum ProjectError
{
    /// <summary>The project, or the person, doesn't exist (or isn't visible to the caller).</summary>
    NotFound,

    /// <summary>Only the project's Lead can change its visibility.</summary>
    NotLead,

    /// <summary>The project has no Lead yet; a workspace admin appoints one first.</summary>
    NoLead,

    /// <summary>The destination project or folder isn't one the caller can open.</summary>
    NoAccess,

    /// <summary>The move would let more people read the conversation; the caller must confirm first.</summary>
    ConfirmationRequired,

    /// <summary>The folder belongs to a different project than the destination.</summary>
    FolderInOtherProject,
}

/// <summary>Thrown by the Phase 149 project services when a rule refuses an operation.</summary>
public sealed class ProjectException : SovrantException
{
    public ProjectError Error { get; }

    public ProjectException() : this(ProjectError.NotFound) { }
    public ProjectException(string message) : base(message) { Error = ProjectError.NotFound; }
    public ProjectException(string message, Exception? inner) : base(message, inner) { Error = ProjectError.NotFound; }

    public ProjectException(ProjectError error) : base(ProjectAccessRules.Describe(error))
    {
        Error = error;
    }
}

/// <summary>
/// Who can read a conversation that lives in some project. <see cref="Users"/> is <c>null</c> when the whole
/// workspace can (a Team project, or no project at all); otherwise it is exactly those people (a Private
/// project's members). Workspace admins can always open a Private project and are never listed.
/// </summary>
public sealed record ProjectAudience(IReadOnlySet<string>? Users)
{
    /// <summary>Everyone in the workspace.</summary>
    public static ProjectAudience Everyone { get; } = new((IReadOnlySet<string>?)null);

    /// <summary>The audience of <paramref name="project"/> given its members; <see cref="Everyone"/> for no project.</summary>
    public static ProjectAudience Of(Project? project, IReadOnlyList<ProjectMember> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        return project is null || project.Visibility == ProjectVisibility.Team
            ? Everyone
            : new ProjectAudience(members.Select(m => m.UserId).ToHashSet(StringComparer.Ordinal));
    }
}

/// <summary>The outcome of <see cref="ProjectAccessRules.AssessMove"/>.</summary>
/// <param name="WidensAccess">True when someone who couldn't read the conversation before could after the move.</param>
/// <param name="NewReaders">The people who gain access when that is a known set; <c>null</c> when the whole workspace does.</param>
public sealed record MoveImpact(bool WidensAccess, IReadOnlyList<string>? NewReaders)
{
    /// <summary>A move that changes nobody's access.</summary>
    public static MoveImpact None { get; } = new(false, []);
}

/// <summary>
/// Phase 149 — the Team/Private rules, as pure functions over a project and its members (like
/// <see cref="Sovrant.Runtime.Session.SessionFolderRules"/>). The stores and services enforce them on
/// every write; the Web and Desktop dialogs use the same checks to ask before a risky change.
/// </summary>
public static class ProjectAccessRules
{
    /// <summary>Whether <paramref name="userId"/> can open the project.</summary>
    /// <param name="isWorkspaceMember">Whether the person belongs to the project's workspace at all.</param>
    /// <param name="isWorkspaceAdmin">Whether the person is an Owner or Admin of that workspace.</param>
    public static bool CanOpen(Project project, IReadOnlyList<ProjectMember> members, string userId, bool isWorkspaceMember, bool isWorkspaceAdmin)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(members);
        if (!isWorkspaceMember)
            return false;
        if (project.Visibility == ProjectVisibility.Team || isWorkspaceAdmin)
            return true;
        return members.Any(m => string.Equals(m.UserId, userId, StringComparison.Ordinal));
    }

    /// <summary><c>true</c> when <paramref name="userId"/> is one of the project's Leads.</summary>
    public static bool IsLead(IReadOnlyList<ProjectMember> members, string userId)
    {
        ArgumentNullException.ThrowIfNull(members);
        return members.Any(m => m.Role == ProjectRole.Lead && string.Equals(m.UserId, userId, StringComparison.Ordinal));
    }

    /// <summary>
    /// Checks changing a project's visibility; <c>null</c> when allowed. Only a Lead can do it, in either direction.
    /// Workspace admins aren't special-cased: they appoint a Lead first.
    /// </summary>
    public static ProjectError? CheckSetVisibility(IReadOnlyList<ProjectMember> members, string actingUserId)
    {
        ArgumentNullException.ThrowIfNull(members);
        if (!members.Any(m => m.Role == ProjectRole.Lead))
            return ProjectError.NoLead;
        return IsLead(members, actingUserId) ? null : ProjectError.NotLead;
    }

    /// <summary>
    /// The people who will lose access when a Team project becomes Private and only <paramref name="keepUserIds"/>
    /// (plus the Leads) stay. Workspace admins keep access whatever is chosen, so they are never listed.
    /// </summary>
    public static IReadOnlyList<string> UsersWhoLoseAccess(
        IReadOnlyCollection<string> workspaceMemberIds,
        IReadOnlyList<ProjectMember> members,
        IReadOnlyCollection<string> keepUserIds,
        IReadOnlyCollection<string> workspaceAdminIds)
    {
        ArgumentNullException.ThrowIfNull(workspaceMemberIds);
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(keepUserIds);
        ArgumentNullException.ThrowIfNull(workspaceAdminIds);
        var stays = new HashSet<string>(keepUserIds, StringComparer.Ordinal);
        stays.UnionWith(members.Where(m => m.Role == ProjectRole.Lead).Select(m => m.UserId));
        stays.UnionWith(workspaceAdminIds);
        return workspaceMemberIds.Where(u => !stays.Contains(u)).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Whether moving a conversation from <paramref name="from"/> to <paramref name="to"/> lets anyone new read it.
    /// A Private conversation is only ever read by its author, so it never widens; a Shared one widens when the
    /// destination's audience isn't contained in the source's. The caller must confirm before a widening move.
    /// </summary>
    public static MoveImpact AssessMove(ProjectAudience from, ProjectAudience to, bool conversationIsPrivate)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        if (conversationIsPrivate || from.Users is null)
            return MoveImpact.None;
        if (to.Users is null)
            return new MoveImpact(true, null);
        var gained = to.Users.Where(u => !from.Users.Contains(u)).Order(StringComparer.Ordinal).ToList();
        return gained.Count == 0 ? MoveImpact.None : new MoveImpact(true, gained);
    }

    /// <summary>The user-facing sentence for a refusal — shared by the API error body and the dialogs.</summary>
    public static string Describe(ProjectError error) => error switch
    {
        ProjectError.NotFound => "Project not found.",
        ProjectError.NotLead => "Only the project's Lead can change who can open it.",
        ProjectError.NoLead => "This project has no Lead yet. A workspace admin needs to appoint one first.",
        ProjectError.NoAccess => "You can't open that project.",
        ProjectError.ConfirmationRequired => "Moving this conversation lets more people read it. Confirm to continue.",
        ProjectError.FolderInOtherProject => "That folder belongs to a different project.",
        _ => "That project change isn't allowed.",
    };
}
