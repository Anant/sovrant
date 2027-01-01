using System.Text.Json;
using System.Text.Json.Serialization;
using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.Auth;
using Sovrant.Server.Middleware;

// Phase G (8.2) — added workspace-level auth checks to ListProjects and CreateProject.

namespace Sovrant.Server.Routes;

/// <summary>Registers project management endpoints (Phase 36).</summary>
internal static class ProjectRoutes
{
    public static void Map(WebApplication app)
    {
        // Workspace-scoped project list/create.
        app.MapGet("/v1/workspaces/{wid}/projects", ListProjects);
        app.MapPost("/v1/workspaces/{wid}/projects", CreateProject);

        // Project CRUD.
        app.MapGet("/v1/projects/{id}", GetProject);
        app.MapPut("/v1/projects/{id}", UpdateProject);
        app.MapDelete("/v1/projects/{id}", DeleteProject);
        app.MapPost("/v1/projects/{id}/archive", ArchiveProject);
        app.MapPost("/v1/projects/{id}/unarchive", UnarchiveProject);

        // Phase 149 — Team/Private visibility, the Lead, and what a delete would remove.
        app.MapPut("/v1/projects/{id}/visibility", SetVisibility);
        app.MapPost("/v1/projects/{id}/visibility/preview", PreviewVisibility);
        app.MapPost("/v1/projects/{id}/lead", AppointLead);
        app.MapGet("/v1/projects/{id}/delete-impact", GetDeleteImpact);

        // Membership.
        app.MapGet("/v1/projects/{id}/members", ListMembers);
        app.MapPost("/v1/projects/{id}/members", AddMember);
        app.MapDelete("/v1/projects/{id}/members/{userId}", RemoveMember);

        // Config.
        app.MapGet("/v1/projects/{id}/config", GetConfig);
        app.MapPut("/v1/projects/{id}/config", PutConfig);

        // Sessions, usage, memory.
        app.MapGet("/v1/projects/{id}/sessions", ListSessions);
        app.MapGet("/v1/projects/{id}/usage", GetUsage);
        app.MapGet("/v1/projects/{id}/memory", GetMemory);
        app.MapPost("/v1/projects/{id}/memory", AddMemory);
        app.MapDelete("/v1/projects/{id}/memory/{memoryId}", RemoveMemory);
    }

    // ── Workspace-scoped ───────────────────────────────────────────────────

    private static async Task<IResult> ListProjects(
        HttpContext ctx, string wid, bool? includeArchived,
        IProjectService svc, IWorkspaceService wsSvc, CancellationToken ct)
    {
        if (!InputValidation.IsValidResourceId(wid))
            return Results.BadRequest(new { error = "Invalid workspace ID format." });
        var deny = await WorkspaceAuthGuards.RequireWorkspaceAccessAsync(ctx, wid, wsSvc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;
        // Private projects are listed only to their members and workspace admins (a server admin sees everything).
        var projects = ctx.IsAdmin()
            ? await svc.ListAsync(wid, includeArchived ?? false, ct).ConfigureAwait(false)
            : await svc.ListVisibleAsync(wid, HttpContextAuthExtensions.GetUserId(ctx) ?? string.Empty, includeArchived ?? false, ct).ConfigureAwait(false);
        return Results.Ok(new { projects });
    }

    private static async Task<IResult> CreateProject(
        HttpContext ctx, string wid, CreateProjectRequest req,
        IProjectService svc, IWorkspaceService wsSvc, CancellationToken ct)
    {
        if (!InputValidation.IsValidResourceId(wid))
            return Results.BadRequest(new { error = "Invalid workspace ID format." });
        var deny = await WorkspaceAuthGuards.RequireWorkspaceAccessAsync(ctx, wid, wsSvc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;
        ArgumentNullException.ThrowIfNull(req);
        if (string.IsNullOrWhiteSpace(req.Name))
            return Results.BadRequest(new { error = "Name is required." });
        if (string.IsNullOrWhiteSpace(req.Slug))
            return Results.BadRequest(new { error = "Slug is required." });
        if (!InputValidation.IsValidSlug(req.Slug))
            return Results.BadRequest(new { error = "Slug may only contain letters, digits, hyphens, and underscores (max 80 chars)." });

        var visibility = ProjectVisibility.Team;
        if (req.Visibility is not null && !Enum.TryParse(req.Visibility, ignoreCase: true, out visibility))
            return Results.BadRequest(new { error = "Invalid visibility. Must be team or private.", code = "invalid_visibility" });

        try
        {
            // The person who creates a project is its Lead (Phase 149); there is no owner column.
            var project = await svc.CreateAsync(wid, req.Name, req.Slug, req.Description, HttpContextAuthExtensions.GetUserId(ctx), visibility, ct).ConfigureAwait(false);
            return Results.Created($"/v1/projects/{project.ProjectId}", project);
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            return Results.Conflict(new { error = "A project with that slug already exists in this workspace." });
        }
    }

    // ── Auth helper ──────────────────────────────────────────────────────

    /// <summary>
    /// Verifies the caller has access to the given project. Admins always pass;
    /// non-admin callers must be a project member (or have open access).
    /// </summary>
    private static async Task<IResult?> RequireProjectAccess(
        HttpContext ctx, string projectId, IProjectService svc, CancellationToken ct)
    {
        if (ctx.IsAdmin()) return null; // admin — always allowed
        var userId = HttpContextAuthExtensions.GetUserId(ctx) ?? string.Empty;
        if (!await svc.HasAccessAsync(projectId, userId, ct).ConfigureAwait(false))
            return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);
        return null;
    }

    /// <summary>Access that may change the project: a Viewer can read it but not edit, archive or configure it.</summary>
    private static async Task<IResult?> RequireProjectWrite(
        HttpContext ctx, string projectId, IProjectService svc, CancellationToken ct)
    {
        var deny = await RequireProjectAccess(ctx, projectId, svc, ct).ConfigureAwait(false);
        if (deny is not null || ctx.IsAdmin()) return deny;
        var userId = HttpContextAuthExtensions.GetUserId(ctx) ?? string.Empty;
        var members = await svc.ListMembersAsync(projectId, ct).ConfigureAwait(false);
        return members.Any(m => m.Role == ProjectRole.Viewer && string.Equals(m.UserId, userId, StringComparison.Ordinal))
            ? Results.Json(new { error = "Viewers can't change this project." }, statusCode: StatusCodes.Status403Forbidden)
            : null;
    }

    // Workspace access/manage guards live in Sovrant.Server.Auth.WorkspaceAuthGuards.

    // ── Project CRUD ───────────────────────────────────────────────────────

    private static async Task<IResult> GetProject(
        HttpContext ctx, string id, IProjectService svc, CancellationToken ct)
    {
        var deny = await RequireProjectAccess(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        var project = await svc.GetAsync(id, ct).ConfigureAwait(false);
        return project is null ? Results.NotFound(new { error = "Project not found." }) : Results.Ok(project);
    }

    private static async Task<IResult> UpdateProject(
        HttpContext ctx, string id, UpdateProjectRequest req, IProjectService svc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var deny = await RequireProjectWrite(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        var updated = await svc.UpdateAsync(id, req.Name, req.Slug, req.Description, ct).ConfigureAwait(false);
        return updated is null
            ? Results.NotFound(new { error = "Project not found." })
            : Results.Ok(updated);
    }

    private static async Task<IResult> DeleteProject(
        HttpContext ctx, string id, IProjectService svc, IWorkspaceService wsSvc, IArtifactStore artifacts, CancellationToken ct)
    {
        // The project's Lead or a workspace admin can delete it.
        var project = await svc.GetAsync(id, ct).ConfigureAwait(false);
        if (project is null) return Results.NotFound(new { error = "Project not found." });
        var deny = await RequireManageOrLeadAsync(ctx, project, svc, wsSvc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        // Count first so the response says what was removed; then conversations move, folders go, and the files follow.
        var counts = await ProjectArtifacts.CountAsync(artifacts, project, wsSvc, ct).ConfigureAwait(false);
        var deleted = await svc.DeleteAsync(id, ct).ConfigureAwait(false);
        if (!deleted)
            return Results.NotFound(new { error = "Project not found." });

        await ProjectArtifacts.DeleteAsync(artifacts, project, wsSvc, ct).ConfigureAwait(false);
        return Results.Ok(new { deleted = id, artifacts_deleted = counts.Artifacts, documents_deleted = counts.Documents });
    }

    /// <summary>What deleting the project would remove or move: database counts from the service plus artifact and document counts.</summary>
    private static async Task<IResult> GetDeleteImpact(
        HttpContext ctx, string id, IProjectService svc, IWorkspaceService wsSvc, IArtifactStore artifacts, CancellationToken ct)
    {
        var project = await svc.GetAsync(id, ct).ConfigureAwait(false);
        if (project is null) return Results.NotFound(new { error = "Project not found." });
        var deny = await RequireManageOrLeadAsync(ctx, project, svc, wsSvc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        var impact = await svc.GetDeleteImpactAsync(id, HttpContextAuthExtensions.GetUserId(ctx), ct).ConfigureAwait(false);
        var counts = await ProjectArtifacts.CountAsync(artifacts, project, wsSvc, ct).ConfigureAwait(false);
        return Results.Ok(new { impact, artifacts = counts.Artifacts, documents = counts.Documents });
    }

    private static async Task<IResult> ArchiveProject(
        HttpContext ctx, string id, IProjectService svc, CancellationToken ct)
    {
        var deny = await RequireProjectWrite(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        var archived = await svc.ArchiveAsync(id, ct).ConfigureAwait(false);
        return archived
            ? Results.Ok(new { archived = id })
            : Results.BadRequest(new { error = "Project not found or already archived." });
    }

    private static async Task<IResult> UnarchiveProject(
        HttpContext ctx, string id, IProjectService svc, CancellationToken ct)
    {
        var deny = await RequireProjectWrite(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        var unarchived = await svc.UnarchiveAsync(id, ct).ConfigureAwait(false);
        return unarchived
            ? Results.Ok(new { unarchived = id })
            : Results.BadRequest(new { error = "Project not found or not archived." });
    }

    // ── Membership ─────────────────────────────────────────────────────────

    private static async Task<IResult> ListMembers(
        HttpContext ctx, string id, IProjectService svc, CancellationToken ct)
    {
        var deny = await RequireProjectAccess(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        var members = await svc.ListMembersAsync(id, ct).ConfigureAwait(false);
        return Results.Ok(new { members });
    }

    private static async Task<IResult> AddMember(
        HttpContext ctx, string id, AddProjectMemberRequest req, IProjectService svc, IWorkspaceService wsSvc, CancellationToken ct)
    {
        var project = await svc.GetAsync(id, ct).ConfigureAwait(false);
        if (project is null) return Results.NotFound(new { error = "Project not found." });
        var deny = await RequireManageOrLeadAsync(ctx, project, svc, wsSvc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        ArgumentNullException.ThrowIfNull(req);
        if (string.IsNullOrWhiteSpace(req.UserId))
            return Results.BadRequest(new { error = "user_id is required." });

        var role = ProjectRole.Contributor;
        if (req.Role is not null && !Enum.TryParse(req.Role, ignoreCase: true, out role))
            return Results.BadRequest(new { error = "Invalid role. Must be lead, contributor, or viewer." });

        var added = await svc.AddMemberAsync(id, req.UserId, role, ct).ConfigureAwait(false);
        return added
            ? Results.Ok(new { added = true })
            : Results.BadRequest(new { error = "Cannot add member. User may not be a workspace member or project not found." });
    }

    private static async Task<IResult> RemoveMember(
        HttpContext ctx, string id, string userId, IProjectService svc, IWorkspaceService wsSvc, CancellationToken ct)
    {
        if (!InputValidation.IsValidUserId(userId))
            return Results.BadRequest(new { error = "Invalid user ID format." });
        var project = await svc.GetAsync(id, ct).ConfigureAwait(false);
        if (project is null) return Results.NotFound(new { error = "Project not found." });
        var deny = await RequireManageOrLeadAsync(ctx, project, svc, wsSvc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        var removed = await svc.RemoveMemberAsync(id, userId, ct).ConfigureAwait(false);
        return removed
            ? Results.Ok(new { removed = true })
            : Results.NotFound(new { error = "Member not found." });
    }

    // ── Visibility and Lead (Phase 149) ────────────────────────────────────

    /// <summary>
    /// Switches Team ↔ Private. Only the project's Lead can; a workspace admin appoints a Lead first when there is none.
    /// Going Private keeps exactly <c>keep_user_ids</c> plus the Leads.
    /// </summary>
    private static async Task<IResult> SetVisibility(
        HttpContext ctx, string id, SetVisibilityRequest req, IProjectService svc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var deny = await RequireProjectAccess(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;
        if (!Enum.TryParse<ProjectVisibility>(req.Visibility, ignoreCase: true, out var visibility))
            return Results.BadRequest(new { error = "Invalid visibility. Must be team or private.", code = "invalid_visibility" });
        if (req.KeepUserIds is { Count: > 500 })
            return Results.BadRequest(new { error = "Too many people in keep_user_ids." });

        try
        {
            var project = await svc.SetVisibilityAsync(id, HttpContextAuthExtensions.GetUserId(ctx) ?? string.Empty, visibility, req.KeepUserIds, ct).ConfigureAwait(false);
            return Results.Ok(project);
        }
        catch (ProjectException ex)
        {
            return Refused(ex);
        }
    }

    /// <summary>Who would lose access if the project went Private keeping only <c>keep_user_ids</c> and the Leads. Changes nothing.</summary>
    private static async Task<IResult> PreviewVisibility(
        HttpContext ctx, string id, SetVisibilityRequest req, IProjectService svc, IWorkspaceService wsSvc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var deny = await RequireProjectAccess(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;
        var project = await svc.GetAsync(id, ct).ConfigureAwait(false);
        if (project is null) return Results.NotFound(new { error = "Project not found." });

        var members = await svc.ListMembersAsync(id, ct).ConfigureAwait(false);
        if (ProjectAccessRules.CheckSetVisibility(members, HttpContextAuthExtensions.GetUserId(ctx) ?? string.Empty) is { } refused)
            return Refused(new ProjectException(refused));

        var workspaceMembers = await wsSvc.ListMembersAsync(project.WorkspaceId, ct).ConfigureAwait(false);
        var lose = ProjectAccessRules.UsersWhoLoseAccess(
            workspaceMembers.Select(m => m.UserId).ToList(),
            members,
            req.KeepUserIds ?? [],
            workspaceMembers.Where(m => m.Role is WorkspaceRole.Owner or WorkspaceRole.Admin).Select(m => m.UserId).ToList());
        return Results.Ok(new { loses_access = lose, workspace_members = workspaceMembers.Count });
    }

    /// <summary>Appoints a Lead. A workspace admin, or an existing Lead, can.</summary>
    private static async Task<IResult> AppointLead(
        HttpContext ctx, string id, AppointLeadRequest req, IProjectService svc, IWorkspaceService wsSvc, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        var project = await svc.GetAsync(id, ct).ConfigureAwait(false);
        if (project is null) return Results.NotFound(new { error = "Project not found." });
        var deny = await RequireManageOrLeadAsync(ctx, project, svc, wsSvc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;
        if (string.IsNullOrWhiteSpace(req.UserId) || !InputValidation.IsValidUserId(req.UserId))
            return Results.BadRequest(new { error = "user_id is required." });

        return await svc.AppointLeadAsync(id, req.UserId, ct).ConfigureAwait(false)
            ? Results.Ok(new { lead = req.UserId })
            : Results.BadRequest(new { error = "That person isn't a member of the project's workspace." });
    }

    /// <summary>Allows a workspace admin (or server admin) or one of the project's Leads.</summary>
    private static async Task<IResult?> RequireManageOrLeadAsync(
        HttpContext ctx, Project project, IProjectService svc, IWorkspaceService wsSvc, CancellationToken ct)
    {
        var byRole = await WorkspaceAuthGuards.RequireWorkspaceManageAsync(ctx, project.WorkspaceId, wsSvc, ct).ConfigureAwait(false);
        if (byRole is null)
            return null;
        var members = await svc.ListMembersAsync(project.ProjectId, ct).ConfigureAwait(false);
        return ProjectAccessRules.IsLead(members, HttpContextAuthExtensions.GetUserId(ctx) ?? string.Empty)
            ? null
            : Results.Json(new { error = "Only the project's Lead or a workspace admin can do that.", code = "not_lead" }, statusCode: StatusCodes.Status403Forbidden);
    }

    /// <summary>NotFound → 404, NotLead/NoAccess → 403, NoLead/ConfirmationRequired → 409, anything else → 400. The body carries the code and sentence.</summary>
    internal static IResult Refused(ProjectException ex)
    {
        var (status, code) = ex.Error switch
        {
            ProjectError.NotFound => (StatusCodes.Status404NotFound, "not_found"),
            ProjectError.NotLead => (StatusCodes.Status403Forbidden, "not_lead"),
            ProjectError.NoAccess => (StatusCodes.Status403Forbidden, "no_access"),
            ProjectError.NoLead => (StatusCodes.Status409Conflict, "no_lead"),
            ProjectError.ConfirmationRequired => (StatusCodes.Status409Conflict, "confirmation_required"),
            ProjectError.FolderInOtherProject => (StatusCodes.Status400BadRequest, "wrong_project"),
            _ => (StatusCodes.Status400BadRequest, "refused"),
        };
        return Results.Json(new { error = ex.Message, code }, statusCode: status);
    }

    // ── Config ─────────────────────────────────────────────────────────────

    private static async Task<IResult> GetConfig(
        HttpContext ctx, string id, bool? resolved, IProjectService svc, CancellationToken ct)
    {
        var deny = await RequireProjectAccess(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        var config = (resolved ?? false)
            ? await svc.GetResolvedConfigAsync(id, ct).ConfigureAwait(false)
            : await svc.GetConfigAsync(id, ct).ConfigureAwait(false);
        return Results.Ok(new { config });
    }

    private static async Task<IResult> PutConfig(
        HttpContext ctx, string id, Dictionary<string, string> values, IProjectService svc, IFolderService folders, CancellationToken ct)
    {
        var deny = await RequireProjectWrite(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        ArgumentNullException.ThrowIfNull(values);

        // The folders on disk decide where the tools may go, so only a Lead changes them and each one is checked.
        var hasFolders = values.Remove(FolderKeys.Folders, out var folderList);
        var hasSaveHere = values.Remove(FolderKeys.SaveHere, out var saveHere);
        if (hasFolders || hasSaveHere)
        {
            if (!await folders.CanEditAsync(FolderOwner.Project, id, HttpContextAuthExtensions.GetUserId(ctx) ?? string.Empty, ct).ConfigureAwait(false))
                return DiskFolderRoutes.Forbidden(folders);

            var current = await folders.GetAsync(FolderOwner.Project, id, ct).ConfigureAwait(false);
            IReadOnlyList<string> wanted;
            try
            {
                wanted = hasFolders ? JsonSerializer.Deserialize<List<string>>(folderList ?? "[]") ?? [] : current.Listed;
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = $"{FolderKeys.Folders} must be a JSON array of folders." });
            }

            var keep = current.SaveHere is { } now && wanted.Contains(now) ? now : null;
            if (await folders.SetAsync(FolderOwner.Project, id, wanted, hasSaveHere ? saveHere : keep, ct).ConfigureAwait(false) is { } problem)
                return Results.BadRequest(new { error = problem });
        }

        await svc.SetConfigAsync(id, values, ct).ConfigureAwait(false);
        return Results.Ok(new { updated = true });
    }

    // ── Sessions, Usage, Memory ────────────────────────────────────────────

    private static async Task<IResult> ListSessions(
        HttpContext ctx, string id, IProjectService svc, CancellationToken ct)
    {
        var deny = await RequireProjectAccess(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        var sessions = await svc.ListSessionsAsync(id, ct).ConfigureAwait(false);
        return Results.Ok(new { sessions });
    }

    private static async Task<IResult> GetUsage(
        HttpContext ctx, string id, IProjectService svc, CancellationToken ct)
    {
        var deny = await RequireProjectAccess(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        var usage = await svc.GetUsageAsync(id, ct).ConfigureAwait(false);
        return Results.Ok(usage);
    }

    private static async Task<IResult> GetMemory(
        HttpContext ctx, string id, string? layer, IProjectService svc, CancellationToken ct)
    {
        var deny = await RequireProjectAccess(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;

        var memory = await svc.GetMemoryAsync(id, layer, ctx.GetUserId(), ct).ConfigureAwait(false);
        return Results.Ok(new { memory });
    }

    private static async Task<IResult> AddMemory(HttpContext ctx, string id, AddProjectMemoryRequest req, IProjectService svc,
        IWorkspaceService workspaces, CancellationToken ct)
    {
        var deny = await RequireProjectWrite(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;
        if (string.IsNullOrWhiteSpace(req.Content))
            return Results.BadRequest(new { error = "'content' is required." });
        if (await svc.GetAsync(id, ct).ConfigureAwait(false) is not { } project)
            return Results.NotFound();
        var now = DateTimeOffset.UtcNow;
        var entry = new WorkspaceMemoryEntry
        {
            MemoryId = $"mem-{Guid.NewGuid():N}",
            WorkspaceId = project.WorkspaceId,
            ProjectId = id,
            Layer = string.IsNullOrWhiteSpace(req.Layer) ? "note" : req.Layer,
            Content = req.Content.Trim(),
            OwnerUserId = ctx.GetUserId() ?? string.Empty,
            IsPrivate = req.IsPrivate ?? false,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await workspaces.SaveMemoryAsync(entry, ct).ConfigureAwait(false);
        return Results.Json(entry, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> RemoveMemory(HttpContext ctx, string id, string memoryId, IProjectService svc,
        IWorkspaceService workspaces, CancellationToken ct)
    {
        var deny = await RequireProjectWrite(ctx, id, svc, ct).ConfigureAwait(false);
        if (deny is not null) return deny;
        // Only an entry of this project that the caller can see.
        var visible = await svc.GetMemoryAsync(id, viewerUserId: ctx.GetUserId(), ct: ct).ConfigureAwait(false);
        return visible.Any(m => m.MemoryId == memoryId && m.ProjectId == id)
            && await workspaces.DeleteMemoryAsync(memoryId, ct).ConfigureAwait(false)
                ? Results.NoContent()
                : Results.NotFound();
    }
}

// ── Request DTOs ───────────────────────────────────────────────────────────

internal sealed record AddProjectMemoryRequest(
    [property: JsonPropertyName("content")] string? Content,
    [property: JsonPropertyName("layer")] string? Layer,
    [property: JsonPropertyName("is_private")] bool? IsPrivate);

internal sealed class CreateProjectRequest
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("slug")]
    public string? Slug { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    /// <summary>"team" (default) or "private".</summary>
    [JsonPropertyName("visibility")]
    public string? Visibility { get; init; }
}

internal sealed class UpdateProjectRequest
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("slug")]
    public string? Slug { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }
}

internal sealed class SetVisibilityRequest
{
    /// <summary>"team" or "private".</summary>
    [JsonPropertyName("visibility")]
    public string? Visibility { get; init; }

    /// <summary>Going Private: who stays, besides the Leads. Nobody is added unasked.</summary>
    [JsonPropertyName("keep_user_ids")]
    public List<string>? KeepUserIds { get; init; }
}

internal sealed class AppointLeadRequest
{
    [JsonPropertyName("user_id")]
    public string? UserId { get; init; }
}

internal sealed class AddProjectMemberRequest
{
    [JsonPropertyName("user_id")]
    public string? UserId { get; init; }

    [JsonPropertyName("role")]
    public string? Role { get; init; }
}
