using System.Text.Json.Serialization;
using Sovrant.Runtime.Providers;
using Sovrant.Server.Auth;

namespace Sovrant.Server.Routes;

/// <summary>
/// Admin only: the install's providers and which workspaces may use them (Phase 146 step 3). A key is accepted
/// and never returned.
/// </summary>
internal static class ProviderRoutes
{
    public static void Map(WebApplication app)
    {
        var providers = app.MapGroup("/v1/providers").AddEndpointFilter(AdminOnly);

        providers.MapGet("", async (IProviderAdmin admin, CancellationToken ct) =>
            Results.Ok(new { providers = await admin.ListAsync(ct).ConfigureAwait(false) }));

        providers.MapPost("", async (ProviderDraft draft, HttpContext ctx, IProviderAdmin admin, CancellationToken ct) =>
        {
            var result = await admin.AddAsync(ctx.GetUserId() ?? string.Empty, draft, ct).ConfigureAwait(false);
            return result.Provider is { } added
                ? Results.Created($"/v1/providers/{added.Id}", added)
                : Results.BadRequest(new { error = result.Problem });
        });

        providers.MapGet("/default-set", async (IProviderAdmin admin, CancellationToken ct) =>
            Results.Ok(new { provider_ids = await admin.GetAllowedAsync(null, ct).ConfigureAwait(false) }));

        providers.MapPut("/default-set", (ProviderListRequest req, IProviderAdmin admin, CancellationToken ct) =>
            SetAsync(admin, null, req, ct));

        providers.MapGet("/{id}", async (string id, IProviderAdmin admin, CancellationToken ct) =>
            (await admin.ListAsync(ct).ConfigureAwait(false)).FirstOrDefault(p => p.Id == id) is { } found
                ? Results.Ok(found)
                : NotFound());

        providers.MapPut("/{id}", async (string id, ProviderChange change, IProviderAdmin admin, CancellationToken ct) =>
        {
            var result = await admin.UpdateAsync(id, change, ct).ConfigureAwait(false);
            if (result.NotFound)
                return NotFound();
            return result.Provider is { } saved ? Results.Ok(saved) : Results.BadRequest(new { error = result.Problem });
        });

        providers.MapDelete("/{id}", async (string id, IProviderAdmin admin, CancellationToken ct) =>
            await admin.DeleteAsync(id, ct).ConfigureAwait(false) ? Results.NoContent() : NotFound());

        providers.MapPost("/{id}/test", async (string id, ProviderTestRequest? req, IProviderAdmin admin, CancellationToken ct) =>
        {
            var result = await admin.TestAsync(id, req?.BaseUrl, req?.ApiKey, ct).ConfigureAwait(false);
            return Results.Ok(new { ok = result.Ok, message = result.Message });
        });

        providers.MapGet("/{id}/models", async (string id, IProviderAdmin admin, CancellationToken ct) =>
            Results.Ok(new { models = await admin.ListModelsAsync(id, ct).ConfigureAwait(false) }));

        var workspaces = app.MapGroup("/v1/workspaces/{id}/providers").AddEndpointFilter(AdminOnly);

        workspaces.MapGet("", async (string id, IProviderAdmin admin, CancellationToken ct) =>
            Results.Ok(new { provider_ids = await admin.GetAllowedAsync(id, ct).ConfigureAwait(false) }));

        workspaces.MapPut("", (string id, ProviderListRequest req, IProviderAdmin admin, CancellationToken ct) =>
            SetAsync(admin, id, req, ct));
    }

    private static async Task<IResult> SetAsync(IProviderAdmin admin, string? workspaceId, ProviderListRequest req, CancellationToken ct)
    {
        if (req.ProviderIds is null)
            return Results.BadRequest(new { error = "Send provider_ids." });
        return await admin.SetAllowedAsync(workspaceId, req.ProviderIds, ct).ConfigureAwait(false) is { } problem
            ? Results.BadRequest(new { error = problem })
            : Results.Ok(new { provider_ids = await admin.GetAllowedAsync(workspaceId, ct).ConfigureAwait(false) });
    }

    private static ValueTask<object?> AdminOnly(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        context.HttpContext.IsAdmin()
            ? next(context)
            : ValueTask.FromResult<object?>(Results.Json(
                new { error = "Only an admin can manage providers." }, statusCode: StatusCodes.Status403Forbidden));

    private static IResult NotFound() => Results.NotFound(new { error = "Not found." });
}

internal sealed record ProviderListRequest([property: JsonPropertyName("provider_ids")] IReadOnlyList<string>? ProviderIds);

internal sealed record ProviderTestRequest(
    [property: JsonPropertyName("base_url")] string? BaseUrl = null,
    [property: JsonPropertyName("api_key")] string? ApiKey = null);
