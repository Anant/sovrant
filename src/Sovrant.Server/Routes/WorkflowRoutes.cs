using System.Text.Json;
using System.Text.Json.Serialization;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workflows;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.Middleware;
using Sovrant.Server.Auth;

namespace Sovrant.Server.Routes;

/// <summary>
/// Phase 51 — HTTP surface for the workflow layer. A workflow is a
/// long-lived goal that the runtime pursues autonomously across one or
/// more engine runs, with an append-only event journal and an acceptance
/// gate. These endpoints let a CLI or UI create workflows, inspect their
/// state, drive them forward one engine cycle at a time, and read the
/// canonical journal.
///
/// Endpoints:
/// <list type="bullet">
///   <item><c>POST /v1/workflows</c> — create a workflow in <c>planning</c> state</item>
///   <item><c>GET /v1/workflows</c> — list workflows (optionally filtered by owner/status)</item>
///   <item><c>GET /v1/workflows/{id}</c> — fetch one workflow record</item>
///   <item><c>POST /v1/workflows/{id}/run</c> — drive the workflow forward one engine cycle</item>
///   <item><c>GET /v1/workflows/{id}/events</c> — full event journal for the workflow</item>
///   <item><c>POST /v1/workflows/plan</c> — create a workflow and generate its plan for review (2.0)</item>
///   <item><c>PUT /v1/workflows/{id}/plan</c> — replace the plan with an edited one before it runs (2.0)</item>
///   <item><c>POST /v1/workflows/{id}/cancel</c> — cancel a workflow that hasn't finished (2.0)</item>
/// </list>
/// </summary>
internal static class WorkflowRoutes
{
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public static void Map(WebApplication app)
    {
        app.MapPost("/v1/workflows", async (
            CreateWorkflowRequest req,
            HttpContext ctx,
            IWorkflowStore store,
            WorkflowSessionNotifier sessionNotifier,
            IProjectService projects,
            IWorkspaceService workspaces,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Goal))
                return Results.BadRequest(new { error = "goal is required." });

            var (workspaceId, refused) = await PlaceAsync(ctx, req.WorkspaceId, req.ProjectId, projects, workspaces, ct);
            if (refused is not null)
                return refused;

            var callerId = HttpContextAuthExtensions.GetUserId(ctx);
            var workflow = await store.CreateAsync(
                req.Goal, req.SessionId, workspaceId, req.ProjectId, callerId, ct);
            await sessionNotifier.NotifyCreatedAsync(workflow, ctx.Request.Headers["X-Folder-Id"].FirstOrDefault(), ct);
            return Results.Json(workflow, s_jsonOptions, statusCode: 201);
        });

        app.MapGet("/v1/workflows", async (
            string? ownerUserId,
            string? status,
            int? limit,
            HttpContext ctx,
            IWorkflowStore store,
            CancellationToken ct) =>
        {
            WorkflowStatus? statusFilter = null;
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<WorkflowStatus>(status, ignoreCase: true, out var parsed))
                    return Results.BadRequest(new { error = $"unknown status '{status}'" });
                statusFilter = parsed;
            }

            // Non-admin callers can only see their own workflows.
            if (!HttpContextAuthExtensions.IsAdmin(ctx))
                ownerUserId = HttpContextAuthExtensions.GetUserId(ctx);

            var workflows = await store.ListAsync(ownerUserId, statusFilter, limit ?? 100, ct);
            return Results.Json(new { workflows }, s_jsonOptions);
        });

        app.MapGet("/v1/workflows/{id}", async (
            string id,
            HttpContext ctx,
            IWorkflowStore store,
            CancellationToken ct) =>
        {
            var workflow = await store.GetAsync(id, ct);
            if (workflow is null)
                return Results.NotFound(new { error = $"workflow '{id}' not found" });
            if (!HttpContextAuthExtensions.IsAdmin(ctx) &&
                !string.Equals(workflow.OwnerUserId, HttpContextAuthExtensions.GetUserId(ctx), StringComparison.Ordinal))
                return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);
            return Results.Json(workflow, s_jsonOptions);
        });

        app.MapPost("/v1/workflows/{id}/run", async (
            string id,
            HttpContext ctx,
            IWorkflowStore store,
            IWorkflowExecutor executor,
            IHostApplicationLifetime host,
            ILoggerFactory loggers,
            bool? wait,
            CancellationToken ct) =>
        {
            var workflow = await store.GetAsync(id, ct);
            if (workflow is null)
                return Results.NotFound(new { error = $"workflow '{id}' not found" });
            if (!HttpContextAuthExtensions.IsAdmin(ctx) &&
                !string.Equals(workflow.OwnerUserId, HttpContextAuthExtensions.GetUserId(ctx), StringComparison.Ordinal))
                return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);

            try
            {
                if (wait != false)
                    return Results.Json(await executor.RunAsync(id, ct), s_jsonOptions);

                // The caller watches the journal instead: the run carries on after this request ends.
                var run = Task.Run(() => executor.RunAsync(id, host.ApplicationStopping), CancellationToken.None);
                _ = run.ContinueWith(
                    failed => LogBackgroundRunFailed(loggers.CreateLogger(nameof(WorkflowRoutes)), id, failed.Exception),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                // Long enough to hear a refusal to start, such as a plan that is not ready.
                if (await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(1), ct)) == run)
                    await run;
                return Results.Accepted($"/v1/workflows/{id}", new { id });
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("not found", StringComparison.Ordinal))
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (WorkflowPlanNotReadyException ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict);
            }
        });

        app.MapGet("/v1/workflows/{id}/events", async (
            string id,
            HttpContext ctx,
            IWorkflowStore store,
            CancellationToken ct) =>
        {
            var workflow = await store.GetAsync(id, ct);
            if (workflow is null)
                return Results.NotFound(new { error = $"workflow '{id}' not found" });
            if (!HttpContextAuthExtensions.IsAdmin(ctx) &&
                !string.Equals(workflow.OwnerUserId, HttpContextAuthExtensions.GetUserId(ctx), StringComparison.Ordinal))
                return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);
            var events = await store.GetEventsAsync(id, ct);
            return Results.Json(new { events }, s_jsonOptions);
        });

        app.MapGet("/v1/workflows/{id}/progress", async (
            string id,
            HttpContext ctx,
            IWorkflowStore store,
            IRuntimeTraceStore traces,
            CancellationToken ct) =>
        {
            var workflow = await store.GetAsync(id, ct);
            if (workflow is null)
                return Results.NotFound(new { error = $"workflow '{id}' not found" });
            if (!HttpContextAuthExtensions.IsAdmin(ctx) &&
                !string.Equals(workflow.OwnerUserId, HttpContextAuthExtensions.GetUserId(ctx), StringComparison.Ordinal))
                return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);
            var events = await store.GetEventsAsync(id, ct);
            var steps = await WorkflowStepProgress.LoadAsync(traces, workflow.Status, [.. events], ct);
            return Results.Json(new { steps }, s_jsonOptions);
        });

        app.MapGet("/v1/workflows/{id}/export", async (
            string id,
            string? format,
            HttpContext ctx,
            IWorkflowStore store,
            WorkflowExportService exporter,
            CancellationToken ct) =>
        {
            var workflow = await store.GetAsync(id, ct);
            if (workflow is null)
                return Results.NotFound(new { error = $"workflow '{id}' not found" });
            if (!HttpContextAuthExtensions.IsAdmin(ctx) &&
                !string.Equals(workflow.OwnerUserId, HttpContextAuthExtensions.GetUserId(ctx), StringComparison.Ordinal))
                return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);

            if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
            {
                var json = await exporter.ExportJsonAsync(id, ct);
                return Results.Content(json, "application/json");
            }

            var md = await exporter.ExportMarkdownAsync(id, ct);
            return Results.Content(md, "text/markdown");
        });

        // 2.0 — plan first, then run: the same flow as the apps' "Generate Plan first".
        app.MapPost("/v1/workflows/plan", async (
            GeneratePlanRequest req,
            HttpContext ctx,
            WorkflowPlanningService planner,
            IProjectService projects,
            IWorkspaceService workspaces,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Goal))
                return Results.BadRequest(new { error = "goal is required." });
            var (workspaceId, refused) = await PlaceAsync(ctx, req.WorkspaceId, req.ProjectId, projects, workspaces, ct);
            if (refused is not null)
                return refused;
            try
            {
                var workflow = await planner.GenerateAsync(
                    req.Goal, req.SessionId, workspaceId, req.ProjectId,
                    HttpContextAuthExtensions.GetUserId(ctx),
                    ctx.Request.Headers["X-Folder-Id"].FirstOrDefault(), ct);
                return Results.Json(workflow, s_jsonOptions, statusCode: 201);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 422, not 5xx: clients (the JS SDK included) retry 5xx automatically, and each
                // retry would create another workflow.
                return Results.Json(new { error = $"plan generation failed: {ex.Message}" }, statusCode: StatusCodes.Status422UnprocessableEntity);
            }
        });

        app.MapPut("/v1/workflows/{id}/plan", async (
            string id,
            SavePlanRequest req,
            HttpContext ctx,
            IWorkflowStore store,
            WorkflowPlanningService planner,
            CancellationToken ct) =>
        {
            var workflow = await store.GetAsync(id, ct);
            if (workflow is null)
                return Results.NotFound(new { error = $"workflow '{id}' not found" });
            if (!HttpContextAuthExtensions.IsAdmin(ctx) &&
                !string.Equals(workflow.OwnerUserId, HttpContextAuthExtensions.GetUserId(ctx), StringComparison.Ordinal))
                return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);

            var steps = (req.Steps ?? [])
                .Where(s => !string.IsNullOrWhiteSpace(s.Intent))
                .Select((s, i) => new Sovrant.Runtime.Engine.RuntimeStep(
                    i, s.Intent!.Trim(),
                    string.IsNullOrWhiteSpace(s.ExpectedOutcome) ? "step completed successfully" : s.ExpectedOutcome.Trim(),
                    ParseTier(s.Tier)))
                .ToList();
            if (steps.Count == 0)
                return Results.BadRequest(new { error = "a plan needs at least one step with an intent." });

            try
            {
                var saved = await planner.SavePlanAsync(id, steps, ct);
                return Results.Json(saved, s_jsonOptions);
            }
            catch (InvalidOperationException ex)
            {
                // e.g. the workflow has already run: its plan is history, not a draft.
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict);
            }
        });

        app.MapPost("/v1/workflows/{id}/cancel", async (
            string id,
            HttpContext ctx,
            IWorkflowStore store,
            CancellationToken ct) =>
        {
            var workflow = await store.GetAsync(id, ct);
            if (workflow is null)
                return Results.NotFound(new { error = $"workflow '{id}' not found" });
            if (!HttpContextAuthExtensions.IsAdmin(ctx) &&
                !string.Equals(workflow.OwnerUserId, HttpContextAuthExtensions.GetUserId(ctx), StringComparison.Ordinal))
                return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);

            if (!await store.CancelAsync(workflow, ct))
                return Results.Json(new { error = $"workflow '{id}' has already finished ({workflow.Status})." }, statusCode: StatusCodes.Status409Conflict);
            return Results.Json(await store.GetAsync(id, ct), s_jsonOptions);
        });
    }

    /// <summary>
    /// Where a new workflow is filed. A project decides the workspace. Anyone but an admin has to be allowed there.
    /// </summary>
    private static async Task<(string? WorkspaceId, IResult? Refused)> PlaceAsync(
        HttpContext ctx, string? workspaceId, string? projectId, IProjectService projects, IWorkspaceService workspaces, CancellationToken ct)
    {
        var callerId = HttpContextAuthExtensions.GetUserId(ctx) ?? string.Empty;
        var isAdmin = HttpContextAuthExtensions.IsAdmin(ctx);
        if (!string.IsNullOrEmpty(projectId))
        {
            var project = InputValidation.IsValidResourceId(projectId) ? await projects.GetAsync(projectId, ct) : null;
            if (isAdmin)
                return (project?.WorkspaceId ?? workspaceId, null);
            return project is not null && await projects.HasAccessAsync(projectId, callerId, ct)
                ? (project.WorkspaceId, null)
                : (null, Results.NotFound(new { error = "There is no such project." }));
        }

        return string.IsNullOrEmpty(workspaceId) || isAdmin || await workspaces.IsMemberAsync(workspaceId, callerId, ct)
            ? (workspaceId, null)
            : (null, Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden));
    }

    private static readonly Action<ILogger, string, Exception?> s_backgroundRunFailed =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(1, "WorkflowRunFailed"), "Workflow run {WorkflowId} failed");

    private static void LogBackgroundRunFailed(ILogger logger, string id, Exception? ex) => s_backgroundRunFailed(logger, id, ex);

    private static Sovrant.Runtime.Engine.RuntimeModelTier ParseTier(string? tier) => tier?.ToLowerInvariant() switch
    {
        "high" => Sovrant.Runtime.Engine.RuntimeModelTier.High,
        "fast" => Sovrant.Runtime.Engine.RuntimeModelTier.Fast,
        _ => Sovrant.Runtime.Engine.RuntimeModelTier.Standard,
    };

    // snake_case on the wire, like the other request types and the JS SDK. Without these the SDK's
    // session_id / workspace_id / project_id were silently ignored (the default binding is camelCase).
    public sealed record CreateWorkflowRequest(
        [property: JsonPropertyName("goal")] string Goal,
        [property: JsonPropertyName("session_id")] string? SessionId = null,
        [property: JsonPropertyName("workspace_id")] string? WorkspaceId = null,
        [property: JsonPropertyName("project_id")] string? ProjectId = null,
        [property: JsonPropertyName("owner_user_id")] string? OwnerUserId = null);

    public sealed record GeneratePlanRequest(
        [property: JsonPropertyName("goal")] string Goal,
        [property: JsonPropertyName("session_id")] string? SessionId = null,
        [property: JsonPropertyName("workspace_id")] string? WorkspaceId = null,
        [property: JsonPropertyName("project_id")] string? ProjectId = null);

    public sealed record SavePlanRequest(
        [property: JsonPropertyName("steps")] IReadOnlyList<PlanStepRequest>? Steps);

    /// <summary>One plan step: what to do, what "done" looks like, and the model tier (high, standard, fast).</summary>
    public sealed record PlanStepRequest(
        [property: JsonPropertyName("intent")] string? Intent,
        [property: JsonPropertyName("expected_outcome")] string? ExpectedOutcome = null,
        [property: JsonPropertyName("tier")] string? Tier = null);
}
