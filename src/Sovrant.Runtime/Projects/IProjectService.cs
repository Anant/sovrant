using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Projects;

/// <summary>
/// Service for project CRUD, membership, configuration, sessions, usage, and memory.
/// Projects belong to exactly one workspace and inherit its isolation boundary.
/// </summary>
public interface IProjectService
{
    // ── Project CRUD ───────────────────────────────────────────────────────

    /// <summary>
    /// Creates a project within a workspace. When <paramref name="creatorUserId"/> is given, that person is added as the
    /// project's Lead (there is no owner column), and <paramref name="visibility"/> chooses Team or Private.
    /// </summary>
    Task<Project> CreateAsync(string workspaceId, string name, string slug, string? description = null,
        string? creatorUserId = null, ProjectVisibility visibility = ProjectVisibility.Team, CancellationToken ct = default);

    /// <summary>
    /// Lists the projects in a workspace that <paramref name="userId"/> can open: every Team project, plus the Private ones
    /// they are a member of (all of them for workspace admins). Empty when the person isn't in the workspace.
    /// </summary>
    Task<IReadOnlyList<Project>> ListVisibleAsync(string workspaceId, string userId, bool includeArchived = false, CancellationToken ct = default);

    /// <summary>What deleting the project would remove or move (see <see cref="ProjectDeleteImpact"/>), or <c>null</c> if it doesn't exist.</summary>
    Task<ProjectDeleteImpact?> GetDeleteImpactAsync(string projectId, string? viewerUserId = null, CancellationToken ct = default);

    /// <summary>Gets a project by ID.</summary>
    Task<Project?> GetAsync(string projectId, CancellationToken ct = default);

    /// <summary>Lists projects within a workspace.</summary>
    Task<IReadOnlyList<Project>> ListAsync(string workspaceId, bool includeArchived = false, CancellationToken ct = default);

    /// <summary>Updates project name, slug, or description.</summary>
    Task<Project?> UpdateAsync(string projectId, string? name = null, string? slug = null, string? description = null, CancellationToken ct = default);

    /// <summary>Archives a project (soft-delete). Sets archived_at timestamp.</summary>
    Task<bool> ArchiveAsync(string projectId, CancellationToken ct = default);

    /// <summary>Unarchives a project. Clears archived_at timestamp.</summary>
    Task<bool> UnarchiveAsync(string projectId, CancellationToken ct = default);

    /// <summary>
    /// Permanently deletes a project. Its conversations move to "No project" (never deleted), then its folders, config,
    /// members and project memory are removed, in one transaction.
    /// </summary>
    Task<bool> DeleteAsync(string projectId, CancellationToken ct = default);

    /// <summary>
    /// Switches a project between Team and Private. Only a Lead can (workspace admins aren't special-cased). Going Private
    /// leaves exactly <paramref name="keepUserIds"/> plus the Leads as members: nobody is added silently, and members not in
    /// the list lose access. Going Team leaves the member list as it is. Conversations' own Private flags never change.
    /// </summary>
    /// <exception cref="ProjectException">NotFound, NoLead, or NotLead.</exception>
    Task<Project> SetVisibilityAsync(string projectId, string actingUserId, ProjectVisibility visibility, IReadOnlyCollection<string>? keepUserIds = null, CancellationToken ct = default);

    /// <summary>
    /// Appoints <paramref name="userId"/> as a Lead (adding them as a member first if needed). The caller must already have
    /// checked that the acting person is a workspace admin or a Lead. Returns <c>false</c> when the person isn't in the workspace.
    /// </summary>
    Task<bool> AppointLeadAsync(string projectId, string userId, CancellationToken ct = default);

    // ── Membership ─────────────────────────────────────────────────────────

    /// <summary>Lists project members. If no explicit members, returns empty (all workspace members have access).</summary>
    Task<IReadOnlyList<ProjectMember>> ListMembersAsync(string projectId, CancellationToken ct = default);

    /// <summary>Adds a member to a project. User must be a workspace member.</summary>
    Task<bool> AddMemberAsync(string projectId, string userId, ProjectRole role, CancellationToken ct = default);

    /// <summary>Removes a member from a project.</summary>
    Task<bool> RemoveMemberAsync(string projectId, string userId, CancellationToken ct = default);

    /// <summary>
    /// Whether a user can open a project: any workspace member for a Team project; for a Private one, an explicit member
    /// or a workspace admin (see <see cref="ProjectAccessRules.CanOpen"/>).
    /// </summary>
    Task<bool> HasAccessAsync(string projectId, string userId, CancellationToken ct = default);

    // ── Config ─────────────────────────────────────────────────────────────

    /// <summary>Gets project-scoped config key-value pairs.</summary>
    Task<IReadOnlyDictionary<string, string>> GetConfigAsync(string projectId, CancellationToken ct = default);

    /// <summary>Gets resolved config with inheritance: project → workspace → global defaults.</summary>
    Task<IReadOnlyDictionary<string, string>> GetResolvedConfigAsync(string projectId, CancellationToken ct = default);

    /// <summary>Sets project-scoped config key-value pairs.</summary>
    Task SetConfigAsync(string projectId, IReadOnlyDictionary<string, string> values, CancellationToken ct = default);

    // ── Sessions ───────────────────────────────────────────────────────────

    /// <summary>Lists session IDs scoped to a project.</summary>
    Task<IReadOnlyList<string>> ListSessionsAsync(string projectId, CancellationToken ct = default);

    // ── Usage ──────────────────────────────────────────────────────────────

    /// <summary>Gets aggregated token usage for a project.</summary>
    Task<ProjectUsage> GetUsageAsync(string projectId, CancellationToken ct = default);

    // ── Memory ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Lists project-scoped memory + inherited workspace memory: what is shared, and the private entries of
    /// <paramref name="viewerUserId"/>.
    /// </summary>
    Task<IReadOnlyList<WorkspaceMemoryEntry>> GetMemoryAsync(string projectId, string? layer = null, string? viewerUserId = null, CancellationToken ct = default);
}
