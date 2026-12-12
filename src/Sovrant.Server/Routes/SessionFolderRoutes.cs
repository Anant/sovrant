using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Server.Auth;
using Sovrant.Server.ServerConfig;

namespace Sovrant.Server.Routes;

/// <summary>
/// Phase 133 — conversation folder endpoints. Folders are personal: every call
/// acts on the caller's own tree, admins included, and another user's folder or
/// conversation is indistinguishable from one that doesn't exist (404).
/// </summary>
internal static class SessionFolderRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/session-folders", ListFolders);
        app.MapPost("/v1/session-folders", CreateFolder);
        app.MapPatch("/v1/session-folders/{id}", UpdateFolder);
        app.MapDelete("/v1/session-folders/{id}", DeleteFolder);
        app.MapPut("/v1/sessions/{id}/folder", MoveSession);

        // Phase 149 — moving a conversation between projects, and what a move would change.
        app.MapPut("/v1/sessions/{id}/project", MoveSessionToProject);
        app.MapGet("/v1/sessions/{id}/move-impact", GetMoveImpact);
    }

    private static async Task<IResult> ListFolders(HttpContext ctx, ISessionFolderStore store, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return Results.Unauthorized();
        var folders = await store.ListAsync(me, ct).ConfigureAwait(false);
        return Results.Ok(new { folders = folders.Select(SessionFolderDto.From).ToList() });
    }

    private static async Task<IResult> CreateFolder(
        HttpContext ctx, CreateSessionFolderRequest req, ISessionFolderStore store, IProjectService projects, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return Results.Unauthorized();
        try
        {
            SessionFolder folder;
            if (req.ProjectId is null)
            {
                // No project given: a top-level folder is a "No project" folder, a subfolder joins its parent's project.
                folder = await store.CreateAsync(me, req.Name ?? string.Empty, req.ParentFolderId, ct).ConfigureAwait(false);
            }
            else
            {
                if (!InputValidation.IsValidResourceId(req.ProjectId))
                    return Results.BadRequest(new { error = "Invalid project ID format." });
                if (!await projects.HasAccessAsync(req.ProjectId, me, ct).ConfigureAwait(false))
                    return ProjectRoutes.Refused(new ProjectException(ProjectError.NoAccess));
                folder = await store.CreateInProjectAsync(me, req.Name ?? string.Empty, req.ParentFolderId, req.ProjectId, ct).ConfigureAwait(false);
            }
            return Results.Json(SessionFolderDto.From(folder), statusCode: StatusCodes.Status201Created);
        }
        catch (SessionFolderException ex)
        {
            return Refused(ex);
        }
    }

    /// <summary>
    /// Renames and/or moves a folder. <c>parent_folder_id</c> is only a move when the
    /// property is present: <c>null</c> moves to the top level, absent leaves it put.
    /// </summary>
    private static async Task<IResult> UpdateFolder(
        string id, HttpContext ctx, ISessionFolderStore store, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return Results.Unauthorized();

        JsonDocument body;
        try
        {
            body = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "Body must be a JSON object." });
        }

        using (body)
        {
            var root = body.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return Results.BadRequest(new { error = "Body must be a JSON object." });

            var hasName = root.TryGetProperty("name", out var nameProp);
            var hasParent = root.TryGetProperty("parent_folder_id", out var parentProp);
            if (!hasName && !hasParent)
                return Results.BadRequest(new { error = "Provide 'name' and/or 'parent_folder_id'." });
            if (hasName && nameProp.ValueKind != JsonValueKind.String)
                return Results.BadRequest(new { error = "'name' must be a string." });
            if (hasParent && parentProp.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                return Results.BadRequest(new { error = "'parent_folder_id' must be a string or null." });

            try
            {
                SessionFolder? folder = null;
                if (hasParent)
                    folder = await store.MoveAsync(me, id, parentProp.ValueKind == JsonValueKind.Null ? null : parentProp.GetString(), ct).ConfigureAwait(false);
                if (hasName)
                    folder = await store.RenameAsync(me, id, nameProp.GetString()!, ct).ConfigureAwait(false);
                return Results.Ok(SessionFolderDto.From(folder!));
            }
            catch (SessionFolderException ex)
            {
                return Refused(ex);
            }
        }
    }

    private static async Task<IResult> DeleteFolder(
        string id, HttpContext ctx, ISessionFolderStore store, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return Results.Unauthorized();
        return await store.DeleteAsync(me, id, ct).ConfigureAwait(false)
            ? Results.NoContent()
            : Results.NotFound(new { error = SessionFolderRules.Describe(SessionFolderError.NotFound) });
    }

    private static async Task<IResult> MoveSession(
        string id, HttpContext ctx, MoveSessionToFolderRequest req, ISessionFolderStore store, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return Results.Unauthorized();
        if (!InputValidation.IsValidSessionId(id))
            return Results.BadRequest(new { error = "Invalid session ID format." });
        try
        {
            return await store.MoveSessionAsync(me, id, req.FolderId, ct).ConfigureAwait(false)
                ? Results.NoContent()
                : Results.NotFound(new { error = $"Session '{id}' not found." });
        }
        catch (SessionFolderException ex)
        {
            return Refused(ex);
        }
    }

    /// <summary>
    /// Moves one of the caller's conversations into a project (and optionally one of their folders in it). A move that
    /// would let more people read it answers 409 <c>confirmation_required</c> with the impact, unless
    /// <c>confirm_widening</c> is true; <c>make_private</c> sets the conversation Private in the same call.
    /// </summary>
    private static async Task<IResult> MoveSessionToProject(
        string id, HttpContext ctx, MoveSessionToProjectRequest req, IProjectConversationMover mover, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return Results.Unauthorized();
        if (!InputValidation.IsValidSessionId(id))
            return Results.BadRequest(new { error = "Invalid session ID format." });
        if (req.ProjectId is not null && !InputValidation.IsValidResourceId(req.ProjectId))
            return Results.BadRequest(new { error = "Invalid project ID format." });
        try
        {
            await mover.MoveAsync(me, id, req.ProjectId, req.FolderId, req.ConfirmWidening, req.MakePrivate, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (ProjectException ex) when (ex.Error == ProjectError.ConfirmationRequired)
        {
            var impact = await mover.AssessAsync(me, id, req.ProjectId, ct).ConfigureAwait(false);
            return Results.Json(
                new { error = ex.Message, code = "confirmation_required", impact = MoveImpactDto.From(impact) },
                statusCode: StatusCodes.Status409Conflict);
        }
        catch (ProjectException ex)
        {
            return ProjectRoutes.Refused(ex);
        }
        catch (SessionFolderException ex)
        {
            return Refused(ex);
        }
    }

    /// <summary>What moving the caller's conversation into <c>project_id</c> (omit for "No project") would change. Changes nothing.</summary>
    private static async Task<IResult> GetMoveImpact(
        string id, string? project_id, HttpContext ctx, IProjectConversationMover mover, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return Results.Unauthorized();
        if (!InputValidation.IsValidSessionId(id))
            return Results.BadRequest(new { error = "Invalid session ID format." });
        if (project_id is not null && !InputValidation.IsValidResourceId(project_id))
            return Results.BadRequest(new { error = "Invalid project ID format." });
        try
        {
            return Results.Ok(MoveImpactDto.From(await mover.AssessAsync(me, id, project_id, ct).ConfigureAwait(false)));
        }
        catch (ProjectException ex)
        {
            return ProjectRoutes.Refused(ex);
        }
    }

    /// <summary>NotFound → 404, a name clash → 409, any other rule refusal → 400. Body carries the code and sentence.</summary>
    private static IResult Refused(SessionFolderException ex)
    {
        var code = ex.Error switch
        {
            SessionFolderError.NotFound => "not_found",
            SessionFolderError.InvalidName => "invalid_name",
            SessionFolderError.DuplicateName => "duplicate_name",
            SessionFolderError.TooDeep => "too_deep",
            SessionFolderError.Cycle => "cycle",
            SessionFolderError.WrongProject => "wrong_project",
            _ => "refused",
        };
        var status = ex.Error switch
        {
            SessionFolderError.NotFound => StatusCodes.Status404NotFound,
            SessionFolderError.DuplicateName => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        };
        return Results.Json(new { error = ex.Message, code }, statusCode: status);
    }
}

internal sealed class CreateSessionFolderRequest
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("parent_folder_id")]
    public string? ParentFolderId { get; init; }

    /// <summary>Phase 149 — the project to create the folder in; omit for a "No project" folder (or a subfolder of its parent's project).</summary>
    [JsonPropertyName("project_id")]
    public string? ProjectId { get; init; }
}

internal sealed class MoveSessionToProjectRequest
{
    /// <summary>The destination project; <c>null</c> moves the conversation to "No project".</summary>
    [JsonPropertyName("project_id")]
    public string? ProjectId { get; init; }

    /// <summary>One of the caller's folders in that project; <c>null</c> leaves the conversation at the project's top level.</summary>
    [JsonPropertyName("folder_id")]
    public string? FolderId { get; init; }

    /// <summary>Confirms a move that lets more people read the conversation.</summary>
    [JsonPropertyName("confirm_widening")]
    public bool ConfirmWidening { get; init; }

    /// <summary>Sets the conversation Private as part of the move ("Move and make it Private"), so nothing is widened.</summary>
    [JsonPropertyName("make_private")]
    public bool MakePrivate { get; init; }
}

internal sealed class MoveImpactDto
{
    [JsonPropertyName("widens_access")]
    public bool WidensAccess { get; init; }

    /// <summary>The people who would gain access, or <c>null</c> when the whole workspace would.</summary>
    [JsonPropertyName("new_readers")]
    public IReadOnlyList<string>? NewReaders { get; init; }

    public static MoveImpactDto From(MoveImpact impact) => new() { WidensAccess = impact.WidensAccess, NewReaders = impact.NewReaders };
}

internal sealed class MoveSessionToFolderRequest
{
    /// <summary>The folder to file the conversation into; <c>null</c> unfiles it.</summary>
    [JsonPropertyName("folder_id")]
    public string? FolderId { get; init; }
}

internal sealed class SessionFolderDto
{
    [JsonPropertyName("folder_id")]
    public string FolderId { get; init; } = string.Empty;

    [JsonPropertyName("parent_folder_id")]
    public string? ParentFolderId { get; init; }

    /// <summary>The project the folder lives in, or <c>null</c> for the built-in "No project" bucket.</summary>
    [JsonPropertyName("project_id")]
    public string? ProjectId { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("sort_order")]
    public int SortOrder { get; init; }

    [JsonPropertyName("created_at")]
    public string CreatedAt { get; init; } = string.Empty;

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; init; } = string.Empty;

    public static SessionFolderDto From(SessionFolder f) => new()
    {
        FolderId = f.FolderId,
        ParentFolderId = f.ParentFolderId,
        ProjectId = f.ProjectId,
        Name = f.Name,
        SortOrder = f.SortOrder,
        CreatedAt = f.CreatedAt.ToString("o", CultureInfo.InvariantCulture),
        UpdatedAt = f.UpdatedAt.ToString("o", CultureInfo.InvariantCulture),
    };
}
