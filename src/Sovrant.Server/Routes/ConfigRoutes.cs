using Sovrant.Api.Routing;
using Sovrant.Runtime.Caching;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.Auth;
using Sovrant.Server.ServerConfig;
using System.Text.Json.Serialization;

namespace Sovrant.Server.Routes;

/// <summary>Registers <c>GET /v1/config</c> and <c>PUT /v1/config</c>.</summary>
internal static class ConfigRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/config", GetConfig);
        app.MapPut("/v1/config", PutConfig);
    }

    private static async Task<IResult> GetConfig(
        MutableServerConfig config,
        ICacheProvider cache,
        HttpContext ctx)
    {
        var cached = await cache.GetAsync<ConfigResponse>("config:current").ConfigureAwait(false);
        if (cached is not null)
        {
            ctx.Response.Headers.CacheControl = $"private, max-age={(int)CacheTtl.Config.TotalSeconds}";
            return Results.Ok(cached);
        }

        var response = new ConfigResponse
        {
            Model = config.Model,
            BaseUrl = config.LlmBaseUrl,
            PermissionMode = config.PermissionMode.ToString().ToLowerInvariant(),
            Provider = config.PinnedProvider,
        };

        await cache.SetAsync("config:current", response, CacheTtl.Config).ConfigureAwait(false);
        ctx.Response.Headers.CacheControl = $"private, max-age={(int)CacheTtl.Config.TotalSeconds}";
        return Results.Ok(response);
    }

    private static async Task<IResult> PutConfig(
        ConfigUpdateRequest req,
        MutableServerConfig config,
        ISmartRouter router,
        CacheInvalidator cacheInvalidator,
        SovrantConfig sovrantConfig,
        IWorkspaceSettingsStore settings,
        HttpContext ctx,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!ctx.IsAdmin()) return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);

        if (req.Model is not null)
        {
            if (!InputValidation.IsValidModelName(req.Model))
                return Results.BadRequest(new { error = "Invalid model name." });
            // The runtime reads its own config; the server's copy is what the API reports.
            config.Model = sovrantConfig.Model = req.Model;
        }

        if (req.BaseUrl is not null)
        {
            if (!Uri.TryCreate(req.BaseUrl, UriKind.Absolute, out var parsed)
                || (parsed.Scheme != "https" && parsed.Scheme != "http"))
                return Results.BadRequest(new { error = "Invalid base_url: must be an absolute http or https URL." });
            if (await SsrfGuard.IsReservedAddressAsync(parsed.Host).ConfigureAwait(false))
                return Results.BadRequest(new { error = "Invalid base_url: internal/reserved addresses are not allowed." });
            config.LlmBaseUrl = req.BaseUrl;
            sovrantConfig.BaseUrl = parsed;
        }

        PermissionMode? mode = Enum.TryParse<PermissionMode>(req.PermissionMode, ignoreCase: true, out var pm) ? pm : null;
        if (mode is { } asked)
            config.PermissionMode = asked;

        if (req.Provider is not null)
        {
            config.PinnedProvider = req.Provider;
            try
            {
                await router.PinProviderAsync(req.Provider, ct).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        }

        await SavedServerSettings.SaveAsync(settings, req.Model, req.BaseUrl, mode, req.Provider, ct).ConfigureAwait(false);

        // Invalidate cached config so the next GET returns fresh data.
        await cacheInvalidator.InvalidateConfigAsync(ct).ConfigureAwait(false);

        return Results.Ok(new ConfigResponse
        {
            Model = config.Model,
            BaseUrl = config.LlmBaseUrl,
            PermissionMode = config.PermissionMode.ToString().ToLowerInvariant(),
            Provider = config.PinnedProvider,
        });
    }
}

/// <summary>Response body for <c>GET /v1/config</c> and <c>PUT /v1/config</c>.</summary>
internal sealed class ConfigResponse
{
    [JsonPropertyName("model")]
    public string Model { get; init; } = string.Empty;

    [JsonPropertyName("base_url")]
    public string BaseUrl { get; init; } = string.Empty;

    [JsonPropertyName("permission_mode")]
    public string PermissionMode { get; init; } = string.Empty;

    [JsonPropertyName("provider")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Provider { get; init; }
}

/// <summary>Request body for <c>PUT /v1/config</c>. All fields are optional.</summary>
internal sealed class ConfigUpdateRequest
{
    [JsonPropertyName("model")]
    public string? Model { get; init; }

    [JsonPropertyName("base_url")]
    public string? BaseUrl { get; init; }

    [JsonPropertyName("permission_mode")]
    public string? PermissionMode { get; init; }

    [JsonPropertyName("provider")]
    public string? Provider { get; init; }
}
