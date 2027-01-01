using System.Text.Json.Serialization;
using Sovrant.Runtime.Memory;
using Sovrant.Runtime.Paging;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.Auth;

namespace Sovrant.Server.Routes;

/// <summary>
/// Phase 146 — a person's own memory: their notes, and the patterns, instincts and session summaries learned
/// from their chats. Every call acts as the signed-in person.
/// </summary>
internal static class MemoryRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/users/me/memory", List);
        app.MapPost("/v1/users/me/memory", Add);
        app.MapDelete("/v1/users/me/memory/{id}", Remove);
    }

    // What is learned is filed under the folder the server runs in, as the chats that taught it were.
    private static string Project => Directory.GetCurrentDirectory();

    private static async Task<IResult> List(HttpContext ctx, IMemoryStore memory, IWorkspaceService workspaces,
        string? kind, string? q, int? offset, int? limit, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return Results.Unauthorized();
        var page = new PageRequest(offset ?? 0, limit ?? PageRequest.DefaultLimit, q);
        switch (kind ?? "notes")
        {
            case "notes":
                var mine = await workspaces.GetPersonalAsync(me, ct).ConfigureAwait(false);
                return Page(mine is null
                    ? PagedResult<WorkspaceMemoryEntry>.Empty
                    : await workspaces.PageMemoryAsync(mine.WorkspaceId, page, viewerUserId: me, ct: ct).ConfigureAwait(false));
            case "patterns":
                return Page(await memory.PagePatternsAsync(Project, page, me, ct).ConfigureAwait(false));
            case "instincts":
                return Page(await memory.PageInstinctsAsync(page, me, ct).ConfigureAwait(false));
            case "summaries":
                return Page(await memory.PageSummariesAsync(Project, page, me, ct).ConfigureAwait(false));
            default:
                return BadKind();
        }
    }

    private static async Task<IResult> Add(HttpContext ctx, AddMemoryRequest req, IWorkspaceService workspaces, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return Results.Unauthorized();
        if (string.IsNullOrWhiteSpace(req.Content))
            return Results.BadRequest(new { error = "'content' is required." });
        if (await workspaces.GetPersonalAsync(me, ct).ConfigureAwait(false) is not { } mine)
            return Results.NotFound(new { error = "You have no personal workspace." });
        var now = DateTimeOffset.UtcNow;
        var entry = new WorkspaceMemoryEntry
        {
            MemoryId = $"mem-{Guid.NewGuid():N}",
            WorkspaceId = mine.WorkspaceId,
            Layer = "note",
            Content = req.Content.Trim(),
            OwnerUserId = me,
            IsPrivate = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await workspaces.SaveMemoryAsync(entry, ct).ConfigureAwait(false);
        return Results.Json(entry, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> Remove(string id, HttpContext ctx, IMemoryStore memory, IWorkspaceService workspaces,
        string? kind, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return Results.Unauthorized();
        // What has no owner belongs to the whole server, so only an admin removes it.
        bool MayRemove(string owner) => owner == me || (string.IsNullOrEmpty(owner) && ctx.IsAdmin());
        switch (kind ?? "notes")
        {
            case "notes":
                if (await workspaces.GetPersonalAsync(me, ct).ConfigureAwait(false) is not { } mine)
                    return Results.NotFound();
                var notes = await workspaces.ListMemoryAsync(mine.WorkspaceId, viewerUserId: me, ct: ct).ConfigureAwait(false);
                return notes.Any(n => n.MemoryId == id) && await workspaces.DeleteMemoryAsync(id, ct).ConfigureAwait(false)
                    ? Results.NoContent()
                    : Results.NotFound();
            case "patterns":
                var patterns = await memory.LoadPatternsAsync(Project, me, ct).ConfigureAwait(false);
                if (patterns.FirstOrDefault(p => p.Id == id) is not { } pattern || !MayRemove(pattern.OwnerUserId ?? string.Empty))
                    return Results.NotFound();
                await memory.RemovePatternAsync(id, Project, ct).ConfigureAwait(false);
                return Results.NoContent();
            case "instincts":
                var instincts = await memory.LoadInstinctsAsync(0, me, ct).ConfigureAwait(false);
                if (instincts.FirstOrDefault(i => i.Id == id) is not { } instinct || !MayRemove(instinct.OwnerUserId ?? string.Empty))
                    return Results.NotFound();
                await memory.RemoveInstinctAsync(id, ct).ConfigureAwait(false);
                return Results.NoContent();
            default:
                return BadKind();
        }
    }

    private static IResult Page<T>(PagedResult<T> page) => Results.Ok(new { items = page.Items, total = page.Total });

    private static IResult BadKind() => Results.BadRequest(new { error = "'kind' is notes, patterns, instincts or summaries." });
}

internal sealed record AddMemoryRequest([property: JsonPropertyName("content")] string? Content);
