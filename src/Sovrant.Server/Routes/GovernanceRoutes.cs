using Sovrant.Runtime.Governance;
using Sovrant.Server.Auth;

namespace Sovrant.Server.Routes;

/// <summary>
/// Admin only: the Governance page's settings (Phase 146 step 3). Code folders and who works in them have their
/// own route, <c>/v1/governance/code-folders</c>.
/// </summary>
internal static class GovernanceRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/governance", async (HttpContext ctx, IGovernanceAdmin admin, CancellationToken ct) =>
            ctx.IsAdmin() ? Results.Ok(await admin.GetAsync(ct).ConfigureAwait(false)) : Forbidden());

        app.MapPatch("/v1/governance", async (GovernanceChanges changes, HttpContext ctx, IGovernanceAdmin admin, CancellationToken ct) =>
        {
            if (!ctx.IsAdmin())
                return Forbidden();
            if (changes.AllowedLocations is not null || changes.CodeFolderUse is not null || changes.FolderLimitOff is not null)
                return Results.BadRequest(new { error = "Code folders are set on /v1/governance/code-folders." });
            return await admin.SaveAsync(changes, ct).ConfigureAwait(false) is { } problem
                ? Results.BadRequest(new { error = problem })
                : Results.Ok(await admin.GetAsync(ct).ConfigureAwait(false));
        });

        app.MapPost("/v1/governance/test-command", async (TestCommandRequest req, HttpContext ctx, IGovernanceAdmin admin, CancellationToken ct) =>
        {
            if (!ctx.IsAdmin())
                return Forbidden();
            return string.IsNullOrWhiteSpace(req.Command)
                ? Results.BadRequest(new { error = "Send a command." })
                : Results.Ok(await admin.TestCommandAsync(req.Command, ct).ConfigureAwait(false));
        });

        app.MapPost("/v1/governance/test-path", async (TestPathRequest req, HttpContext ctx, IGovernanceAdmin admin, CancellationToken ct) =>
        {
            if (!ctx.IsAdmin())
                return Forbidden();
            return string.IsNullOrWhiteSpace(req.Path)
                ? Results.BadRequest(new { error = "Send a path." })
                : Results.Ok(await admin.TestPathAsync(req.Path, ct).ConfigureAwait(false));
        });
    }

    private static IResult Forbidden() =>
        Results.Json(new { error = "Only an admin can manage Governance." }, statusCode: StatusCodes.Status403Forbidden);
}

internal sealed record TestCommandRequest(string? Command);

internal sealed record TestPathRequest(string? Path);
