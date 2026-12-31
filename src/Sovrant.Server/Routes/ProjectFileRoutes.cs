using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Projects;
using Sovrant.Server.Auth;

namespace Sovrant.Server.Routes;

/// <summary>
/// The files in a project's code folders (Phase 146 step 2). Read only, for whoever can open the project.
/// Anything the caller may not see is 404.
/// </summary>
internal static class ProjectFileRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/projects/{id}/files", async (
            string id, string? folder, string? path, HttpContext ctx, IProjectFiles files, IProjectService projects, CancellationToken ct) =>
            await CanOpenAsync(ctx, id, projects, ct).ConfigureAwait(false)
            && await files.ListAsync(id, folder, path, ct).ConfigureAwait(false) is { } listing
                ? Results.Ok(listing)
                : NotFound());

        app.MapGet("/v1/projects/{id}/files/content", async (
            string id, string? folder, string? path, HttpContext ctx, IProjectFiles files, IProjectService projects, CancellationToken ct) =>
        {
            if (string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(path) || !await CanOpenAsync(ctx, id, projects, ct).ConfigureAwait(false)
                || await files.OpenAsync(id, folder, path, ct).ConfigureAwait(false) is not { } content)
                return NotFound();
            return Download(ctx, content, "application/octet-stream", Path.GetFileName(path));
        });

        app.MapGet("/v1/projects/{id}/files/zip", async (
            string id, string? folder, string? path, HttpContext ctx, IProjectFiles files, IProjectService projects, CancellationToken ct) =>
        {
            if (string.IsNullOrEmpty(folder) || !await CanOpenAsync(ctx, id, projects, ct).ConfigureAwait(false))
                return NotFound();
            try
            {
                if (await files.ZipAsync(id, folder, path, ct).ConfigureAwait(false) is not { } zip)
                    return NotFound();
                var name = Path.GetFileName((string.IsNullOrEmpty(path) ? folder : path).TrimEnd('/', '\\'));
                return Download(ctx, zip, "application/zip", $"{(string.IsNullOrEmpty(name) ? "folder" : name)}.zip");
            }
            catch (ProjectFileException ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status413PayloadTooLarge);
            }
        });
    }

    private static IResult Download(HttpContext ctx, Stream content, string type, string name)
    {
        // Saved, never shown: a file from a code folder is not a page of this server.
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(content, type, name);
    }

    private static async Task<bool> CanOpenAsync(HttpContext ctx, string projectId, IProjectService projects, CancellationToken ct) =>
        ctx.GetUserId() is { } me
        && InputValidation.IsValidResourceId(projectId)
        && await projects.GetAsync(projectId, ct).ConfigureAwait(false) is not null
        && (ctx.IsAdmin() || await projects.HasAccessAsync(projectId, me, ct).ConfigureAwait(false));

    private static IResult NotFound() => Results.NotFound(new { error = "There is nothing to show there." });
}
