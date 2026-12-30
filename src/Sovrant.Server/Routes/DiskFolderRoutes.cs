using System.Text.Json.Serialization;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Server.Auth;

namespace Sovrant.Server.Routes;

/// <summary>
/// The folders on this server that Sovrant may use, and what a person asked it to remember (Phase 161).
/// Not to be confused with <see cref="SessionFolderRoutes"/>, which file conversations.
/// </summary>
/// <remarks>
/// Every list is the caller's own, or that of a project they can open. On a shared server these routes only
/// read: folders are set in Governance by an admin (Phase 167).
/// </remarks>
internal static class DiskFolderRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/disk-folders/check", CheckFolder);

        MapList(app, "/v1/users/me/disk-folders", FolderOwner.Person);
        MapList(app, "/v1/projects/{id}/disk-folders", FolderOwner.Project);

        app.MapGet("/v1/sessions/{id}/disk-folders", GetForChat);
        app.MapPost("/v1/sessions/{id}/disk-folders", AddForChat);
        app.MapDelete("/v1/sessions/{id}/disk-folders", RemoveForChat);

        app.MapGet("/v1/users/me/approvals", ListApprovals);
        app.MapDelete("/v1/users/me/approvals/{approvalId}", RevokeApproval);
    }

    /// <summary>Why a folder cannot be chosen, and one to offer instead.</summary>
    private static async Task<IResult> CheckFolder(
        string? folder, string? project_name, HttpContext ctx, IFolderService folders, CancellationToken ct)
    {
        // Only someone who can choose a folder may ask what is on the server.
        if (folders.ServerManaged && !ctx.IsAdmin())
            return Forbidden(folders);
        return Results.Ok(new FolderCheckDto(
            string.IsNullOrWhiteSpace(folder) ? null : await folders.GetProblemAsync(folder, ct).ConfigureAwait(false),
            await folders.SuggestAsync(project_name, ct).ConfigureAwait(false)));
    }

    // ── A person's or a project's list ─────────────────────────────────────

    private static void MapList(WebApplication app, string path, FolderOwner owner)
    {
        app.MapGet(path, async (string? id, HttpContext ctx, IFolderService folders, IProjectService projects, CancellationToken ct) =>
            await OpenAsync(ctx, owner, id, projects, ct).ConfigureAwait(false) is { } ownerId
                ? await ListAsync(ctx, folders, await folders.GetAsync(owner, ownerId, ct).ConfigureAwait(false), ct).ConfigureAwait(false)
                : NotFound());

        app.MapPost(path, (string? id, DiskFolderRequest req, HttpContext ctx, IFolderService folders, IProjectService projects, CancellationToken ct) =>
            ChangeAsync(ctx, owner, id, folders, projects, ownerId => folders.AddAsync(owner, ownerId, req.Folder ?? string.Empty, ct), ct));

        app.MapPut(path, async (string? id, DiskFolderListRequest req, HttpContext ctx, IFolderService folders, IProjectService projects,
            ICodeFolderAdmin admin, CancellationToken ct) =>
        {
            // On a shared server only an admin gives a project its folders (Phase 167).
            if (owner == FolderOwner.Project && folders.ServerManaged && ctx.IsAdmin())
            {
                return InputValidation.IsValidResourceId(id) && await projects.GetAsync(id!, ct).ConfigureAwait(false) is not null
                    ? await CodeFolderRoutes.SetAsync(admin, use => use.Projects, id!, req, ct).ConfigureAwait(false)
                    : NotFound();
            }

            return await ChangeAsync(ctx, owner, id, folders, projects, ownerId => folders.SetAsync(owner, ownerId, req.Folders ?? [], req.SaveHere, ct), ct)
                .ConfigureAwait(false);
        });

        app.MapPut(path + "/save-here", (string? id, DiskFolderRequest req, HttpContext ctx, IFolderService folders, IProjectService projects, CancellationToken ct) =>
            ChangeAsync(ctx, owner, id, folders, projects, ownerId => folders.SetSaveHereAsync(owner, ownerId, req.Folder ?? string.Empty, ct), ct));

        app.MapDelete(path, (string? id, string folder, HttpContext ctx, IFolderService folders, IProjectService projects, CancellationToken ct) =>
            ChangeAsync(ctx, owner, id, folders, projects, async ownerId =>
            {
                await folders.RemoveAsync(owner, ownerId, folder, ct).ConfigureAwait(false);
                return null;
            }, ct));
    }

    /// <summary>The list's owner, or null when the caller may not see it.</summary>
    private static async Task<string?> OpenAsync(HttpContext ctx, FolderOwner owner, string? projectId, IProjectService projects, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return null;
        if (owner == FolderOwner.Person)
            return me;
        return InputValidation.IsValidResourceId(projectId) && (ctx.IsAdmin() || await projects.HasAccessAsync(projectId!, me, ct).ConfigureAwait(false))
            ? projectId
            : null;
    }

    private static async Task<IResult> ChangeAsync(
        HttpContext ctx, FolderOwner owner, string? projectId, IFolderService folders, IProjectService projects, Func<string, Task<string?>> change, CancellationToken ct)
    {
        if (await OpenAsync(ctx, owner, projectId, projects, ct).ConfigureAwait(false) is not { } ownerId)
            return NotFound();
        if (!await folders.CanEditAsync(owner, ownerId, ctx.GetUserId()!, ct).ConfigureAwait(false))
            return Forbidden(folders);
        if (await change(ownerId).ConfigureAwait(false) is { } problem)
            return Results.BadRequest(new { error = problem });
        return await ListAsync(ctx, folders, await folders.GetAsync(owner, ownerId, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
    }

    // ── One conversation ───────────────────────────────────────────────────

    private static async Task<IResult> GetForChat(
        string id, HttpContext ctx, IFolderService folders, ISessionStore sessions, IProjectService projects, CancellationToken ct) =>
        await GetChatAsync(ctx, id, folders, sessions, projects, ct).ConfigureAwait(false) is { } chat
            ? await ListAsync(ctx, folders, chat, ct).ConfigureAwait(false)
            : NotFound();

    private static async Task<IResult> AddForChat(
        string id, DiskFolderRequest req, HttpContext ctx, IFolderService folders, ISessionStore sessions, IProjectService projects, CancellationToken ct)
    {
        if (await GetChatAsync(ctx, id, folders, sessions, projects, ct).ConfigureAwait(false) is null)
            return NotFound();
        if (folders.ServerManaged)
            return Forbidden(folders);
        return await folders.AddForChatAsync(ctx.GetUserId()!, id, req.Folder ?? string.Empty, ct).ConfigureAwait(false) is { } problem
            ? Results.BadRequest(new { error = problem })
            : await GetForChat(id, ctx, folders, sessions, projects, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> RemoveForChat(
        string id, string folder, HttpContext ctx, IFolderService folders, ISessionStore sessions, IProjectService projects, CancellationToken ct)
    {
        if (await GetChatAsync(ctx, id, folders, sessions, projects, ct).ConfigureAwait(false) is null)
            return NotFound();
        if (folders.ServerManaged)
            return Forbidden(folders);
        await folders.RemoveForChatAsync(ctx.GetUserId()!, id, folder, ct).ConfigureAwait(false);
        return await GetForChat(id, ctx, folders, sessions, projects, ct).ConfigureAwait(false);
    }

    internal static IResult Forbidden(IFolderService folders) => Results.Json(
        new
        {
            error = folders.ServerManaged
                ? "Only an admin can change folders on this server, in Governance."
                : "Only the project's Lead can change its folders on disk.",
        },
        statusCode: StatusCodes.Status403Forbidden);

    /// <summary>What applies in the caller's conversation, or null when it is not theirs. A conversation that has no message yet has no owner.</summary>
    private static async Task<ChatFolders?> GetChatAsync(
        HttpContext ctx, string sessionId, IFolderService folders, ISessionStore sessions, IProjectService projects, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me || !InputValidation.IsValidSessionId(sessionId))
            return null;
        if (await sessions.GetOwnerAsync(sessionId, ct).ConfigureAwait(false) is { } owner && owner != me)
            return null;
        var chat = await folders.GetForChatAsync(me, sessionId, ct).ConfigureAwait(false);
        return chat.ProjectId is null || await OpenAsync(ctx, FolderOwner.Project, chat.ProjectId, projects, ct).ConfigureAwait(false) is not null ? chat : null;
    }

    // ── Remembered approvals ───────────────────────────────────────────────

    private static async Task<IResult> ListApprovals(HttpContext ctx, IRememberedApprovalService approvals, CancellationToken ct) =>
        ctx.GetUserId() is { } me
            ? Results.Ok(new RememberedApprovalsDto([.. (await approvals.ListAsync(me, ct).ConfigureAwait(false)).Select(a => new RememberedApprovalDto(a.Id, a.Kind, a.Value, a.Holds))]))
            : NotFound();

    private static async Task<IResult> RevokeApproval(string approvalId, HttpContext ctx, IRememberedApprovalService approvals, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return NotFound();
        await approvals.RevokeAsync(me, approvalId, ct).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static async Task<IResult> ListAsync(HttpContext ctx, IFolderService folders, ChatFolders list, CancellationToken ct)
    {
        var me = ctx.GetUserId()!;
        var canEdit = await folders.CanEditAsync(list.Owner, list.ProjectId ?? me, me, ct).ConfigureAwait(false);
        // On a shared server only an admin sees where folders are; everyone else sees their names (Phase 167).
        var namesOnly = folders.ServerManaged && !ctx.IsAdmin();
        string Shown(string folder) => namesOnly ? FolderWording.ShortName(folder) : folder;
        return Results.Ok(new DiskFoldersDto(
            list.Owner, list.ProjectId, [.. list.Listed.Select(Shown)], [.. list.AddedForChat.Select(Shown)],
            list.SaveHere is { } saveHere ? Shown(saveHere) : null, list.AsksFirst, canEdit,
            namesOnly ? null : await folders.DescribeAdminLimitAsync(ct).ConfigureAwait(false)));
    }

    private static IResult NotFound() => Results.NotFound(new { error = "Not found." });
}

internal sealed record DiskFolderRequest([property: JsonPropertyName("folder")] string? Folder);

internal sealed record DiskFolderListRequest(
    [property: JsonPropertyName("folders")] IReadOnlyList<string>? Folders,
    [property: JsonPropertyName("save_here")] string? SaveHere);
