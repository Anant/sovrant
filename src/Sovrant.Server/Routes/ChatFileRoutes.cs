using Microsoft.AspNetCore.Http.Features;
using Sovrant.Runtime.ChatFiles;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Session;
using Sovrant.Server.Auth;

namespace Sovrant.Server.Routes;

/// <summary>The files attached to chats (Phase 146 step 2). Whoever can read a chat can read its files.</summary>
internal static class ChatFileRoutes
{
    /// <summary>Room for the multipart wrapping around the largest file.</summary>
    private const long MultipartOverhead = 64 * 1024;

    public static void Map(WebApplication app)
    {
        app.MapPost("/v1/sessions/{id}/files", AddAsync).RequireRateLimiting("per-session");
        app.MapGet("/v1/sessions/{id}/files", ListAsync);
        app.MapGet("/v1/sessions/{id}/files/{fileId}", DownloadAsync);
        app.MapDelete("/v1/sessions/{id}/files/{fileId}", RemoveAsync);
    }

    private static async Task<IResult> AddAsync(
        string id, HttpContext ctx, IChatFiles files, ISessionStore sessions, CancellationToken ct)
    {
        if (!await MayUseAsync(ctx, id, sessions, ct).ConfigureAwait(false))
            return NotFound();
        if (!ctx.Request.HasFormContentType)
            return Results.BadRequest(new { error = "Send the file as multipart/form-data, in a field named 'file'." });

        var tooLarge = Results.Json(
            new { error = $"A file can be up to {files.MaxFileBytes / (1024 * 1024)} MB." }, statusCode: StatusCodes.Status413PayloadTooLarge);
        // Only this route takes more than the server's usual limit, and only when the body has not been read.
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body)
            body.MaxRequestBodySize = files.MaxFileBytes + MultipartOverhead;
        if (ctx.Request.ContentLength > files.MaxFileBytes + MultipartOverhead)
            return tooLarge;

        IFormFile? upload;
        try
        {
            upload = (await ctx.Request.ReadFormAsync(ct).ConfigureAwait(false)).Files.GetFile("file");
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return tooLarge;
        }
        catch (InvalidDataException)
        {
            return Results.BadRequest(new { error = "The upload could not be read." });
        }

        if (upload is null)
            return Results.BadRequest(new { error = "No file in the field 'file'." });

        try
        {
            var content = upload.OpenReadStream();
            await using (content.ConfigureAwait(false))
                return Results.Ok(Describe(await files.AddAsync(id, upload.FileName, content, ctx.GetUserId(), ct).ConfigureAwait(false)));
        }
        catch (ChatFileException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private static async Task<IResult> ListAsync(string id, HttpContext ctx, IChatFiles files, ISessionStore sessions, CancellationToken ct)
    {
        if (await VisibleAsync(ctx, id, files, sessions, ct).ConfigureAwait(false) is not { } visible)
            return NotFound();
        return Results.Ok(new { files = visible.Select(Describe), max_file_bytes = files.MaxFileBytes });
    }

    private static async Task<IResult> DownloadAsync(
        string id, string fileId, HttpContext ctx, IChatFiles files, ISessionStore sessions, CancellationToken ct)
    {
        var file = (await VisibleAsync(ctx, id, files, sessions, ct).ConfigureAwait(false))?.FirstOrDefault(f => f.Id == fileId);
        if (file is null || await files.OpenAsync(id, fileId, ct).ConfigureAwait(false) is not { } content)
            return NotFound();
        // Always a download, never shown as a page of this server.
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.Headers["Cache-Control"] = "private, no-store";
        return Results.Stream(content, "application/octet-stream", file.Name);
    }

    private static async Task<IResult> RemoveAsync(
        string id, string fileId, HttpContext ctx, IChatFiles files, ISessionStore sessions, CancellationToken ct)
    {
        if ((await VisibleAsync(ctx, id, files, sessions, ct).ConfigureAwait(false))?.Any(f => f.Id == fileId) != true)
            return NotFound();
        try
        {
            return await files.RemoveAsync(id, fileId, ct).ConfigureAwait(false) ? Results.Ok(new { deleted = fileId }) : NotFound();
        }
        catch (ChatFileException ex)
        {
            return Results.Conflict(new { error = ex.Message });
        }
    }

    /// <summary>
    /// Why a message cannot take these files, or null. Every one must be a file of this chat that the caller can see,
    /// so that a mistyped id is not silently left out.
    /// </summary>
    internal static async Task<string?> CheckMessageFilesAsync(
        HttpContext ctx, string? sessionId, IReadOnlyList<string>? fileIds, IChatFiles files, ISessionStore sessions, CancellationToken ct)
    {
        if (fileIds is not { Count: > 0 })
            return null;
        if (string.IsNullOrWhiteSpace(sessionId))
            return "Files belong to a chat: send 'session_id' with them.";
        if (fileIds.Count > ChatFileLimits.PerMessage)
            return $"A message can have up to {ChatFileLimits.PerMessage} files.";
        var visible = await VisibleAsync(ctx, sessionId, files, sessions, ct).ConfigureAwait(false) ?? [];
        return fileIds.FirstOrDefault(f => visible.All(v => v.Id != f)) is { } missing
            ? $"This chat has no file '{missing}'."
            : null;
    }

    /// <summary>The files the caller can see in the chat, or null when the chat is not theirs.</summary>
    private static async Task<IReadOnlyList<ChatFile>?> VisibleAsync(
        HttpContext ctx, string sessionId, IChatFiles files, ISessionStore sessions, CancellationToken ct)
    {
        if (!InputValidation.IsValidSessionId(sessionId))
            return null;
        var owner = await sessions.GetOwnerAsync(IRuntimeSessionPool.PersistenceId(sessionId), ct).ConfigureAwait(false);
        if (!ctx.IsAdmin() && owner is not null && !string.Equals(owner, ctx.GetUserId(), StringComparison.Ordinal))
            return null;
        var all = await files.ListAsync(sessionId, ct).ConfigureAwait(false);
        // A chat with no message yet has no owner: then each person sees only what they added.
        return owner is null && !ctx.IsAdmin()
            ? [.. all.Where(f => string.Equals(f.UserId, ctx.GetUserId(), StringComparison.Ordinal))]
            : all;
    }

    private static async Task<bool> MayUseAsync(HttpContext ctx, string sessionId, ISessionStore sessions, CancellationToken ct)
    {
        if (!InputValidation.IsValidSessionId(sessionId))
            return false;
        if (ctx.IsAdmin())
            return true;
        var owner = await sessions.GetOwnerAsync(IRuntimeSessionPool.PersistenceId(sessionId), ct).ConfigureAwait(false);
        return owner is null || string.Equals(owner, ctx.GetUserId(), StringComparison.Ordinal);
    }

    private static object Describe(ChatFile file) => new
    {
        id = file.Id,
        name = file.Name,
        size = file.Size,
        added_at = file.AddedAt,
        message_ids = file.MessageIds,
    };

    private static IResult NotFound() => Results.NotFound(new { error = "Not found." });
}
