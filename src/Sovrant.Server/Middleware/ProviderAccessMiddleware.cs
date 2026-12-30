using Sovrant.Api.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.Auth;

namespace Sovrant.Server.Middleware;

/// <summary>
/// Puts a person's model and chat defaults on the conversation before a turn. They run on the model they picked,
/// or one they name that the workspace allows; without either the turn is refused. A caller who is nobody in
/// particular (authentication off) keeps the server's own settings.
/// </summary>
internal sealed class TurnModel(
    IPersonModels models,
    IUserPreferenceStore prefs,
    IWorkspaceSettingsStore settings,
    ISessionStore sessions,
    IProjectService projects,
    WebSearchOptions webSearch)
{
    /// <summary>Returns why the turn is refused, or null when the conversation is ready.</summary>
    /// <param name="fromApp">True for Sovrant's own apps, which show charts and forms in replies.</param>
    public async Task<string?> ApplyAsync(
        HttpContext http, SessionConfig config, string? sessionId, string? requested, bool fromApp, CancellationToken ct)
    {
        if (http.GetUserId() is not { Length: > 0 } userId)
        {
            if (requested is not null) config.Model = requested;
            return null;
        }

        var workspaceId = await WorkspaceAsync(http, sessionId, ct).ConfigureAwait(false);
        var turn = await PersonModels.ForTurnAsync(models, userId, workspaceId, requested ?? config.RequestedModel, ct)
            .ConfigureAwait(false);
        if (turn.Pick is null)
            return turn.Problem;

        config.ProviderProfileId = turn.Pick.ProfileId;
        config.Model = turn.Pick.Model;
        config.MustPickModel = true;

        var defaults = await ChatDefaults.LoadAsync(userId, prefs, settings, webSearch, workspaceId, ct).ConfigureAwait(false);
        var charts = config.ReplyCharts;
        defaults.ApplyTo(config);
        if (!fromApp) config.ReplyCharts = charts; // Other clients can't draw them.
        return null;
    }

    /// <summary>The workspace of the conversation's project, else the one the caller is in.</summary>
    private async Task<string?> WorkspaceAsync(HttpContext http, string? sessionId, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(sessionId)
            && await ProjectOfAsync(sessionId, ct).ConfigureAwait(false) is { } projectId
            && await projects.GetAsync(projectId, ct).ConfigureAwait(false) is { WorkspaceId: { Length: > 0 } workspaceId })
        {
            return workspaceId;
        }

        return http.GetWorkspaceId();
    }

    private async Task<string?> ProjectOfAsync(string sessionId, CancellationToken ct)
    {
        try
        {
            return await sessions.GetProjectIdAsync(IRuntimeSessionPool.PersistenceId(sessionId), ct).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            return null; // A store without project conversations.
        }
    }
}

/// <summary>Refuses a run (swarm, workflow, team) by someone who has no model to run it on.</summary>
internal sealed class ProviderAccessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IPersonModels models)
    {
        if (StartsRun(context.Request)
            && context.GetUserId() is { Length: > 0 } userId
            && await models.GetAsync(userId, context.GetWorkspaceId(), context.RequestAborted).ConfigureAwait(false) is null)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { error = PersonModels.NoModel }).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    internal static bool StartsRun(HttpRequest request)
    {
        if (!HttpMethods.IsPost(request.Method))
            return false;

        var path = (request.Path.Value ?? string.Empty).TrimEnd('/').ToUpperInvariant();
        return path is "/V1/SWARM" or "/V1/SWARM/MANAGER" or "/V1/WORKFLOWS" or "/V1/WORKFLOWS/PLAN"
            || (path.StartsWith("/V1/WORKFLOWS/", StringComparison.Ordinal) && path.EndsWith("/RUN", StringComparison.Ordinal))
            || (path.StartsWith("/V1/TEAMS/", StringComparison.Ordinal) && path.EndsWith("/RUNS", StringComparison.Ordinal));
    }
}
