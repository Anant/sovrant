using System.Text.Json.Serialization;
using System.Threading.Channels;
using Sovrant.Agents.Shared;
using Sovrant.Agents.Templates;
using Sovrant.Runtime.Caching;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Projects;
using Sovrant.Server.Auth;
using Sovrant.Server.Hubs;
using Sovrant.Server.Middleware;
using Sovrant.Server.OpenAi;
using Sovrant.Server.ServerConfig;
using Sovrant.Server.Streaming;
using Sovrant.Tools;

namespace Sovrant.Server.Routes;

/// <summary>Agent definitions and running one (Phase 146 step 4): <c>/v1/agents</c>.</summary>
internal static class AgentRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/agents", (HttpContext ctx, AgentTemplateRegistry registry) =>
            ctx.GetUserId() is null ? Results.Unauthorized() : Json(new { agents = registry.All.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase) }));

        app.MapGet("/v1/agents/{name}", (string name, HttpContext ctx, AgentTemplateRegistry registry) =>
            ctx.GetUserId() is null ? Results.Unauthorized()
            : registry.TryGet(name) is { } agent ? Json(agent)
            : NotFound(name));

        app.MapPost("/v1/agents", (AgentDefinitionRequest req, HttpContext ctx, AgentTemplateRegistry registry, AgentDefinitionWriter writer, ICacheProvider cache, CancellationToken ct) =>
            SaveAsync(req, req.Name, isNew: true, ctx, registry, writer, cache, ct));

        app.MapPut("/v1/agents/{name}", (string name, AgentDefinitionRequest req, HttpContext ctx, AgentTemplateRegistry registry, AgentDefinitionWriter writer, ICacheProvider cache, CancellationToken ct) =>
            SaveAsync(req, name, isNew: false, ctx, registry, writer, cache, ct));

        app.MapDelete("/v1/agents/{name}", DeleteAsync);

        app.MapPost("/v1/agents/{name}/runs", RunAsync).RequireRateLimiting("per-session");
    }

    private static async Task<IResult> SaveAsync(
        AgentDefinitionRequest req, string? name, bool isNew, HttpContext ctx,
        AgentTemplateRegistry registry, AgentDefinitionWriter writer, ICacheProvider cache, CancellationToken ct)
    {
        if (ctx.GetUserId() is null) return Results.Unauthorized();
        if (!ctx.IsAdmin()) return Results.StatusCode(StatusCodes.Status403Forbidden);

        // "templates" is a route of its own.
        if (name is not { Length: > 0 and <= 80 } || AgentDefinitionWriter.ToKebabCase(name) != name || name == "templates")
            return Results.BadRequest(new { error = "A name is up to 80 lower-case letters, digits and hyphens." });
        if (string.IsNullOrWhiteSpace(req.SystemPrompt))
            return Results.BadRequest(new { error = "system_prompt is required." });

        var exists = registry.TryGet(name) is not null;
        if (isNew && exists) return Results.Conflict(new { error = $"There is already an agent called '{name}'." });
        if (!isNew && !exists) return NotFound(name);

        var agent = new AgentTemplate(
            name, req.Role, req.RecommendedLevel, req.AllowedTools ?? [], req.SystemPrompt, false, req.Description);
        await writer.SaveAsync(agent, ct).ConfigureAwait(false);
        await ForgetCachedAsync(cache, name, ct).ConfigureAwait(false);
        return Json(registry.TryGet(name) ?? agent, isNew ? StatusCodes.Status201Created : StatusCodes.Status200OK);
    }

    private static async Task<IResult> DeleteAsync(
        string name, HttpContext ctx, AgentTemplateRegistry registry, AgentDefinitionWriter writer, ICacheProvider cache, CancellationToken ct)
    {
        if (ctx.GetUserId() is null) return Results.Unauthorized();
        if (!ctx.IsAdmin()) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (registry.TryGet(name) is null) return NotFound(name);
        if (!await writer.DeleteAsync(name, ct).ConfigureAwait(false))
            return Results.Conflict(new { error = "A built-in agent can't be deleted." });

        await ForgetCachedAsync(cache, name, ct).ConfigureAwait(false);
        return Results.NoContent();
    }

    /// <summary>
    /// Runs one agent and streams it like a chat: what it asks, when the caller said it can answer, then what it
    /// answered. It runs as the caller, on the caller's model, under the server's Governance.
    /// </summary>
    private static async Task RunAsync(
        string name,
        AgentRunRequest req,
        HttpContext ctx,
        AgentTemplateRegistry registry,
        AdHocAgentRunner runner,
        TurnModel turnModel,
        MutableServerConfig serverConfig,
        IProjectService projects,
        ToolRegistrar toolRegistrar,
        CancellationToken ct)
    {
        if (ctx.GetUserId() is not { } userId)
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (registry.TryGet(name) is null)
        {
            await RefuseAsync(ctx, StatusCodes.Status404NotFound, $"There is no agent called '{name}'.", ct).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(req.Prompt))
        {
            await RefuseAsync(ctx, StatusCodes.Status400BadRequest, "prompt is required.", ct).ConfigureAwait(false);
            return;
        }

        if (req.ProjectId is { } projectId)
        {
            var project = InputValidation.IsValidResourceId(projectId) ? await projects.GetAsync(projectId, ct).ConfigureAwait(false) : null;
            if (project is null || (!ctx.IsAdmin() && !await projects.HasAccessAsync(projectId, userId, ct).ConfigureAwait(false)))
            {
                await RefuseAsync(ctx, StatusCodes.Status404NotFound, "There is no such project.", ct).ConfigureAwait(false);
                return;
            }

            // The run belongs to the project's workspace, as a chat in it does.
            ctx.Items[SovrantHttpContextKeys.WorkspaceId] = project.WorkspaceId;
        }

        toolRegistrar.RegisterAll();
        var config = new SessionConfig { OwnerUserId = userId };
        if (await turnModel.ApplyAsync(ctx, config, sessionId: null, requested: null, fromApp: true, ct).ConfigureAwait(false) is { } problem)
        {
            await RefuseAsync(ctx, StatusCodes.Status403Forbidden, problem, ct).ConfigureAwait(false);
            return;
        }

        // As for a chat: a caller that can answer is asked before anything changes.
        if (req.Ask && serverConfig.PermissionMode != PermissionMode.Plan)
            config.PermissionMode = PermissionMode.Default;

        var runId = $"run-{Guid.NewGuid():N}";
        var model = config.Model ?? serverConfig.Model;
        SseWriter.SetSseHeaders(ctx.Response);
        await SseWriter.WriteChunkAsync(ctx.Response, SseWriter.RunChunk(runId, model, "run_started"), ct).ConfigureAwait(false);

        var asks = Channel.CreateUnbounded<ApprovalQuestion>(new() { SingleReader = true });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = PumpAsync(stop.Token);
        try
        {
            await foreach (var asked in asks.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                await SseWriter.WriteChunkAsync(ctx.Response, SseWriter.AskChunk(runId, model, asked), ct).ConfigureAwait(false);

            var result = await run.ConfigureAwait(false);
            await SseWriter.WriteChunkAsync(ctx.Response,
                SseWriter.RunChunk(runId, model, "run_finished", result.Output, result.Success ? null : result.Error ?? "The run failed."), ct)
                .ConfigureAwait(false);
            await SseWriter.WriteDoneAsync(ctx.Response, ct).ConfigureAwait(false);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await ((Task)run).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task<AdHocAgentRunResult> PumpAsync(CancellationToken token)
        {
            try
            {
                using var session = SessionContext.Push(config);
                using var questions = req.Ask
                    ? HubApprovals.BeginTurn(ChatRoutes.AskConnection(userId, runId), q => asks.Writer.TryWrite(q), token, answersQuestions: true)
                    : null;
                return await runner.RunAsync(
                    name, req.Prompt, ctx.GetWorkspaceId() ?? string.Empty, req.ProjectId, userId, req.FolderId, runId, token).ConfigureAwait(false);
            }
            finally
            {
                asks.Writer.TryComplete();
            }
        }
    }

    private static async Task ForgetCachedAsync(ICacheProvider cache, string name, CancellationToken ct)
    {
        await cache.RemoveAsync("templates:list", ct).ConfigureAwait(false);
        await cache.RemoveAsync($"templates:{name}", ct).ConfigureAwait(false);
    }

    private static Task RefuseAsync(HttpContext ctx, int status, string error, CancellationToken ct)
    {
        ctx.Response.StatusCode = status;
        return ctx.Response.WriteAsJsonAsync(new { error }, ct);
    }

    private static IResult Json(object value, int status = StatusCodes.Status200OK) =>
        Results.Json(value, AgentWorkbenchJson.Options, statusCode: status);

    private static IResult NotFound(string name) => Results.NotFound(new { error = $"There is no agent called '{name}'." });
}

internal sealed class AgentDefinitionRequest
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("role")]
    [JsonConverter(typeof(JsonStringEnumConverter<Sovrant.Agents.Models.AgentRole>))]
    public Sovrant.Agents.Models.AgentRole Role { get; init; } = Sovrant.Agents.Models.AgentRole.General;

    [JsonPropertyName("recommended_level")]
    [JsonConverter(typeof(JsonStringEnumConverter<RecommendedLevel>))]
    public RecommendedLevel RecommendedLevel { get; init; } = RecommendedLevel.Standard;

    [JsonPropertyName("allowed_tools")]
    public IReadOnlyList<string>? AllowedTools { get; init; }

    [JsonPropertyName("system_prompt")]
    public string SystemPrompt { get; init; } = string.Empty;
}

internal sealed class AgentRunRequest
{
    [JsonPropertyName("prompt")]
    public string Prompt { get; init; } = string.Empty;

    [JsonPropertyName("project_id")]
    public string? ProjectId { get; init; }

    [JsonPropertyName("folder_id")]
    public string? FolderId { get; init; }

    /// <summary>The caller can answer what the agent asks, on <c>/v1/sessions/{run_id}/asks/{askId}</c>.</summary>
    [JsonPropertyName("ask")]
    public bool Ask { get; init; }
}
