using System.Text.Json.Serialization;
using Sovrant.Runtime.Folders;
using Sovrant.Server.Auth;

namespace Sovrant.Server.Routes;

/// <summary>
/// Admin only: the server's code folders and who works in them (Governance → Code folders, Phase 167), and one
/// person's folders. A project's folders are written on <c>/v1/projects/{id}/disk-folders</c>.
/// </summary>
internal static class CodeFolderRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/governance/code-folders", async (HttpContext ctx, ICodeFolderAdmin admin, CancellationToken ct) =>
            ctx.IsAdmin() ? Results.Ok(await admin.GetAsync(ct).ConfigureAwait(false)) : Forbidden());

        app.MapPut("/v1/governance/code-folders", async (CodeFoldersRequest req, HttpContext ctx, ICodeFolderAdmin admin, CancellationToken ct) =>
        {
            if (!ctx.IsAdmin())
                return Forbidden();
            if (req.Folders is null || req.Use is null)
                return Results.BadRequest(new { error = "Send both folders and use." });
            return await admin.SaveAsync(req.Folders, req.Use, ct).ConfigureAwait(false) is { } problem
                ? Results.BadRequest(new { error = problem })
                : Results.Ok(await admin.GetAsync(ct).ConfigureAwait(false));
        });

        app.MapGet("/v1/users/{id}/disk-folders", async (string id, HttpContext ctx, ICodeFolderAdmin admin, CancellationToken ct) =>
        {
            if (!ctx.IsAdmin())
                return Forbidden();
            if (!InputValidation.IsValidResourceId(id))
                return Results.NotFound(new { error = "Not found." });
            var use = (await admin.GetAsync(ct).ConfigureAwait(false)).Use;
            return Results.Ok(Grant(use.People.TryGetValue(id, out var grant) ? grant : new([])));
        });

        app.MapPut("/v1/users/{id}/disk-folders", async (
            string id, DiskFolderListRequest req, HttpContext ctx, ICodeFolderAdmin admin, CancellationToken ct) =>
        {
            if (!ctx.IsAdmin())
                return Forbidden();
            return InputValidation.IsValidResourceId(id)
                ? await SetAsync(admin, use => use.People, id, req, ct).ConfigureAwait(false)
                : Results.NotFound(new { error = "Not found." });
        });
    }

    /// <summary>Gives one project or person these folders, or none when the list is empty.</summary>
    public static async Task<IResult> SetAsync(
        ICodeFolderAdmin admin, Func<CodeFolderUse, IDictionary<string, CodeFolderGrant>> list, string id, DiskFolderListRequest req, CancellationToken ct)
    {
        var current = await admin.GetAsync(ct).ConfigureAwait(false);
        var grant = new CodeFolderGrant(req.Folders ?? [], req.SaveHere);
        var map = list(current.Use);
        if (grant.Folders.Count == 0)
            map.Remove(id);
        else
            map[id] = grant;

        return await admin.SaveAsync([.. current.Folders.Select(f => f.Path)], current.Use, ct).ConfigureAwait(false) is { } problem
            ? Results.BadRequest(new { error = problem })
            : Results.Ok(Grant(grant));
    }

    private static object Grant(CodeFolderGrant grant) => new { folders = grant.Folders, save_here = grant.NewFiles };

    private static IResult Forbidden() =>
        Results.Json(new { error = "Only an admin can manage code folders." }, statusCode: StatusCodes.Status403Forbidden);
}

internal sealed record CodeFoldersRequest(
    [property: JsonPropertyName("folders")] IReadOnlyList<string>? Folders,
    [property: JsonPropertyName("use")] CodeFolderUse? Use);
