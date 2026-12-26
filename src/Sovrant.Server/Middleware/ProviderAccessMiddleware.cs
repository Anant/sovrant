using Sovrant.Runtime.Config;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.Auth;
using Sovrant.Server.ServerConfig;

namespace Sovrant.Server.Middleware;

/// <summary>
/// Members may only run models on a provider their workspace allows. Server sends every turn to its
/// own configured provider, so a member's request is refused when the workspace doesn't allow that one.
/// Admins configure the providers and are not limited.
/// </summary>
internal sealed class ProviderAccess(
    IProviderProfileStore profiles,
    IWorkspaceSettingsStore settings,
    SovrantConfig config,
    MutableServerConfig serverConfig)
{
    public const string Refusal =
        "This workspace doesn't allow the server's model provider. Ask an admin to allow it.";

    public async Task<bool> IsAllowedAsync(string userId, string? workspaceId, CancellationToken ct)
    {
        var workspace = string.IsNullOrEmpty(workspaceId) ? WorkspaceIdentity.DefaultPersonalFor(userId) : workspaceId;
        var allowed = await profiles.ListUserAndWorkspaceAsync(userId, workspace, settings, ct).ConfigureAwait(false);
        var server = Address(config.BaseUrl?.ToString() ?? serverConfig.LlmBaseUrl);
        return allowed.Any(p => string.Equals(Address(p.BaseUrl), server, StringComparison.OrdinalIgnoreCase));
    }

    private static string Address(string url) => url.Trim().TrimEnd('/');
}

/// <summary>Applies <see cref="ProviderAccess"/> to every REST call that starts model work.</summary>
internal sealed class ProviderAccessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, ProviderAccess access)
    {
        if (StartsModelWork(context.Request)
            && context.GetUserId() is { Length: > 0 } userId
            && !context.IsAdmin()
            && !await access.IsAllowedAsync(userId, context.GetWorkspaceId(), context.RequestAborted).ConfigureAwait(false))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = ProviderAccess.Refusal }).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    internal static bool StartsModelWork(HttpRequest request)
    {
        if (!HttpMethods.IsPost(request.Method))
            return false;

        var path = (request.Path.Value ?? string.Empty).TrimEnd('/').ToUpperInvariant();
        return path is "/V1/CHAT/COMPLETIONS" or "/V1/AG-UI" or "/V1/WEBHOOK" or "/V1/SWARM" or "/V1/SWARM/MANAGER"
                or "/V1/WORKFLOWS" or "/V1/WORKFLOWS/PLAN"
            || (path.StartsWith("/V1/WORKFLOWS/", StringComparison.Ordinal) && path.EndsWith("/RUN", StringComparison.Ordinal))
            || (path.StartsWith("/V1/TEAMS/", StringComparison.Ordinal) && path.EndsWith("/RUNS", StringComparison.Ordinal));
    }
}
