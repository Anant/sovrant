using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.Auth;
using Sovrant.Server.Middleware;

namespace Sovrant.Server.Routes;

/// <summary>
/// Phase 169 — the Library of a server's workspaces. Every call acts as the signed-in person: what they can see, add and
/// change is the Library service's decision, the same as in the apps.
/// </summary>
internal static class LibraryRoutes
{
    private const int MaxFileBytes = 25 * 1024 * 1024;

    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/library", List);
        app.MapGet("/v1/library/viewer", Viewer);
        app.MapGet("/v1/library/{id}/text", Text);
        app.MapPost("/v1/library/pages", AddPage);
        app.MapPost("/v1/library/documents", AddDocument);
        app.MapPut("/v1/library/{id}/content", Replace);
        app.MapPatch("/v1/library/{id}", Update);
        app.MapDelete("/v1/library/{id}", Remove);
    }

    private static Task<IResult> List(HttpContext ctx, ILibraryService library, string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer =>
        {
            var items = await library.ListAsync(viewer, ct).ConfigureAwait(false);
            return Results.Ok(new { items = items.Select(i => LibraryItemDto.From(viewer, i)).ToList() });
        }, ct);

    // What the caller may add to, so a connected app can show only what will be allowed.
    private static Task<IResult> Viewer(HttpContext ctx, ILibraryService library, string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, viewer => Task.FromResult(Results.Ok(new LibraryViewerDto(
            viewer.UserId, viewer.WorkspaceId, viewer.Role.ToString().ToLowerInvariant(), viewer.Projects, viewer.ServerAdmin))), ct);

    private static Task<IResult> Text(string id, HttpContext ctx, ILibraryService library, string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer =>
            await Seen(library, viewer, id, ct).ConfigureAwait(false) is null
                ? Results.NotFound()
                : Results.Ok(new { text = await library.GetTextAsync(viewer, id, ct).ConfigureAwait(false) }), ct);

    private static Task<IResult> AddPage(HttpContext ctx, AddLibraryPageRequest req, ILibraryService library, string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer =>
        {
            if (!TryAudience(req.Scope, req.ProjectId, out var audience) || !TryUse(req.Use, out var use))
                return Results.BadRequest(new { error = "'scope' is me, project or team; 'use' is relevant, always or off." });
            var item = await library.AddPageAsync(viewer, audience!, req.Name ?? string.Empty, req.Text ?? string.Empty,
                use ?? LibraryUse.Relevant, ct).ConfigureAwait(false);
            return Results.Json(LibraryItemDto.From(viewer, item), statusCode: StatusCodes.Status201Created);
        }, ct);

    // The file is the request body, so a large document isn't held twice as text.
    private static Task<IResult> AddDocument(HttpContext ctx, ILibraryService library, string? file_name, string? scope,
        string? project_id, string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer =>
        {
            if (string.IsNullOrWhiteSpace(file_name) || !TryAudience(scope, project_id, out var audience))
                return Results.BadRequest(new { error = "'file_name' is required; 'scope' is me, project or team." });
            if (await ReadBodyAsync(ctx, ct).ConfigureAwait(false) is not { } content)
                return TooLarge();
            var item = await library.AddDocumentAsync(viewer, audience!, file_name, content, "api", ct).ConfigureAwait(false);
            return Results.Json(LibraryItemDto.From(viewer, item), statusCode: StatusCodes.Status201Created);
        }, ct);

    private static Task<IResult> Replace(string id, HttpContext ctx, ILibraryService library, string? file_name,
        string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer =>
        {
            if (await Seen(library, viewer, id, ct).ConfigureAwait(false) is null)
                return Results.NotFound();
            if (string.IsNullOrWhiteSpace(file_name))
                return Results.BadRequest(new { error = "'file_name' is required." });
            if (await ReadBodyAsync(ctx, ct).ConfigureAwait(false) is not { } content)
                return TooLarge();
            return Results.Ok(LibraryItemDto.From(viewer, await library.ReplaceAsync(viewer, id, file_name, content, ct).ConfigureAwait(false)));
        }, ct);

    private static Task<IResult> Update(string id, HttpContext ctx, UpdateLibraryItemRequest req, ILibraryService library,
        string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer =>
        {
            if (await Seen(library, viewer, id, ct).ConfigureAwait(false) is null)
                return Results.NotFound();
            LibraryAudience? audience = null;
            if (req.Scope is not null && !TryAudience(req.Scope, req.ProjectId, out audience))
                return Results.BadRequest(new { error = "'scope' is me, project or team." });
            if (!TryUse(req.Use, out var use))
                return Results.BadRequest(new { error = "'use' is relevant, always or off." });
            var item = await library.UpdateAsync(viewer, id, req.Name, audience, use, req.Text, ct).ConfigureAwait(false);
            return Results.Ok(LibraryItemDto.From(viewer, item));
        }, ct);

    private static Task<IResult> Remove(string id, HttpContext ctx, ILibraryService library, string? workspace_id, CancellationToken ct) =>
        AsViewer(ctx, library, workspace_id, async viewer =>
        {
            if (await Seen(library, viewer, id, ct).ConfigureAwait(false) is null)
                return Results.NotFound();
            await library.RemoveAsync(viewer, id, ct).ConfigureAwait(false);
            return Results.NoContent();
        }, ct);

    /// <summary>
    /// Runs <paramref name="act"/> as the caller in the workspace named, the request's own, or their personal one.
    /// A server admin who isn't a member gets no more than anyone else.
    /// </summary>
    private static async Task<IResult> AsViewer(HttpContext ctx, ILibraryService library, string? workspaceId,
        Func<LibraryViewer, Task<IResult>> act, CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } me)
            return Results.Unauthorized();
        var workspace = workspaceId ?? ctx.GetWorkspaceId() ?? WorkspaceIdentity.DefaultPersonalFor(me);
        if (await library.ViewerAsync(me, workspace, ct).ConfigureAwait(false) is not { } viewer)
            return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);
        try
        {
            return await act(viewer).ConfigureAwait(false);
        }
        catch (LibraryException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    // An item the caller can't see answers like one that doesn't exist.
    private static async Task<LibraryItem?> Seen(ILibraryService library, LibraryViewer viewer, string id, CancellationToken ct) =>
        (await library.ListAsync(viewer, ct).ConfigureAwait(false)).FirstOrDefault(i => i.ItemId == id);

    private static async Task<byte[]?> ReadBodyAsync(HttpContext ctx, CancellationToken ct)
    {
        if (ctx.Request.ContentLength > MaxFileBytes)
            return null;
        // These two routes take files; the server's general limit is smaller than one.
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = MaxFileBytes;
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await ctx.Request.Body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (copy.Length + read > MaxFileBytes)
                return null;
            await copy.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        return copy.ToArray();
    }

    private static IResult TooLarge() =>
        Results.Json(new { error = "A file can be up to 25 MB." }, statusCode: StatusCodes.Status413PayloadTooLarge);

    private static bool TryAudience(string? scope, string? projectId, out LibraryAudience? audience)
    {
        audience = scope?.ToUpperInvariant() switch
        {
            null or "" or "ME" => LibraryAudience.JustMe,
            "PROJECT" when !string.IsNullOrEmpty(projectId) => new LibraryAudience(LibraryScope.Project, projectId),
            "TEAM" => new LibraryAudience(LibraryScope.Team),
            _ => null,
        };
        return audience is not null;
    }

    private static bool TryUse(string? value, out LibraryUse? use)
    {
        use = value?.ToUpperInvariant() switch
        {
            "RELEVANT" => LibraryUse.Relevant,
            "ALWAYS" => LibraryUse.Always,
            "OFF" => LibraryUse.Off,
            _ => null,
        };
        return value is null || use is not null;
    }
}

internal sealed record LibraryViewerDto(
    [property: JsonPropertyName("user_id")] string UserId,
    [property: JsonPropertyName("workspace_id")] string WorkspaceId,
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("projects")] IReadOnlyDictionary<string, bool> Projects,
    [property: JsonPropertyName("server_admin")] bool? ServerAdmin);

internal sealed record AddLibraryPageRequest(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("scope")] string? Scope,
    [property: JsonPropertyName("project_id")] string? ProjectId,
    [property: JsonPropertyName("use")] string? Use);

internal sealed record UpdateLibraryItemRequest(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("scope")] string? Scope,
    [property: JsonPropertyName("project_id")] string? ProjectId,
    [property: JsonPropertyName("use")] string? Use);

#pragma warning disable CA1308 // the API's values are lower case
internal sealed record LibraryItemDto(
    [property: JsonPropertyName("item_id")] string ItemId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("scope")] string Scope,
    [property: JsonPropertyName("project_id")] string? ProjectId,
    [property: JsonPropertyName("use")] string Use,
    [property: JsonPropertyName("file_name")] string? FileName,
    [property: JsonPropertyName("page_count")] int? PageCount,
    [property: JsonPropertyName("readable")] bool Readable,
    [property: JsonPropertyName("can_manage")] bool CanManage,
    [property: JsonPropertyName("added_at")] DateTimeOffset AddedAt,
    [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt,
    [property: JsonPropertyName("workspace_id")] string WorkspaceId,
    [property: JsonPropertyName("owner_user_id")] string OwnerUserId,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("char_count")] int CharCount)
{
    public static LibraryItemDto From(LibraryViewer viewer, LibraryItem i) => new(
        i.ItemId, i.Name, i.Kind.ToString().ToLowerInvariant(), i.Scope.ToString().ToLowerInvariant(), i.ProjectId,
        i.Use.ToString().ToLowerInvariant(), i.FileName, i.PageCount, i.Readable, LibraryAccess.CanManage(viewer, i),
        i.AddedAt, i.UpdatedAt, i.WorkspaceId, i.OwnerUserId, i.Source, i.CharCount);
}
#pragma warning restore CA1308
