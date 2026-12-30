using Sovrant.Client.Remote;
using Sovrant.Runtime.Artifacts;

namespace Sovrant.Web.Services;

/// <summary>
/// The Artifacts links while Web is connected to a Server (Phase 146 step 2): the file is fetched with the
/// signed-in person's own token, so the Server decides who may have it.
/// </summary>
internal static class ServerArtifacts
{
    public static void Map(WebApplication app)
    {
        app.MapGet(Program.ArtifactRoute, ServeFileAsync);
        app.MapGet("/artifacts/{workspaceId}/{projectId}/{runId}.zip", ServeZipAsync);
    }

    private static async Task<IResult> ServeFileAsync(
        string workspaceId, string projectId, string runId, string relPath,
        HttpContext ctx, IArtifactStore store, WebSessionService session, CancellationToken ct)
    {
        if (!session.IsAuthenticated)
            return Results.Unauthorized();
        if (Scope(workspaceId, projectId, runId) is not { } scope)
            return Results.BadRequest();
        var path = string.Join('/', relPath.Split('/').Select(Uri.UnescapeDataString));
        if (path.Split('/', '\\').Any(part => part is "" or "." or ".."))
            return Results.BadRequest();

        try
        {
            var content = await store.ReadAsync(new ArtifactHandle { Scope = scope }, path, ct).ConfigureAwait(false);
            var extension = Path.GetExtension(path);
            Protect(ctx);
            // Types a browser would render or run are saved instead, as with this app's own files.
            return Results.File(content, ArtifactMime.For(extension),
                fileDownloadName: Program.IsUnsafeInlineType(extension) ? Path.GetFileName(path) : null);
        }
        catch (HttpRequestException ex)
        {
            return Results.StatusCode((int?)ex.StatusCode ?? StatusCodes.Status502BadGateway);
        }
    }

    private static async Task<IResult> ServeZipAsync(
        string workspaceId, string projectId, string runId, HttpContext ctx, IArtifactStore store, WebSessionService session, CancellationToken ct)
    {
        if (!session.IsAuthenticated)
            return Results.Unauthorized();
        if (Scope(workspaceId, projectId, runId) is not { } scope || store is not RemoteArtifactStore remote)
            return Results.BadRequest();
        if (await remote.ZipAsync(scope, ct).ConfigureAwait(false) is not { } zip)
            return Results.NotFound();
        Protect(ctx);
        return Results.File(zip, "application/zip", $"{scope.RunId}.zip");
    }

    private static ArtifactScope? Scope(string workspaceId, string projectId, string runId)
    {
        var (workspace, project, run) = (Uri.UnescapeDataString(workspaceId), Uri.UnescapeDataString(projectId), Uri.UnescapeDataString(runId));
        return LocalArtifactStore.IsValidScopeSegment(workspace)
            && LocalArtifactStore.IsValidScopeSegment(project)
            && LocalArtifactStore.IsValidScopeSegment(run)
                ? new ArtifactScope { WorkspaceId = workspace, ProjectId = project, RunId = run }
                : null;
    }

    private static void Protect(HttpContext ctx)
    {
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        ctx.Response.Headers.CacheControl = "private, no-store";
    }
}
