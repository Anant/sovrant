using System.Text.Json;
using System.Text.Json.Serialization;
using Sovrant.Agents.Models;
using Sovrant.Agents.Orchestration;
using Sovrant.Agents.Teams;
using Sovrant.Agents.Templates;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.Auth;
using Sovrant.Server.Middleware;

namespace Sovrant.Server.Routes;

/// <summary>
/// Phase 52 — team CRUD and team run endpoints.
/// <list type="bullet">
///   <item><c>POST /v1/teams</c> — create a team</item>
///   <item><c>GET /v1/teams</c> — list teams</item>
///   <item><c>GET /v1/teams/{id}</c> — get team + members</item>
///   <item><c>DELETE /v1/teams/{id}</c> — delete a team</item>
///   <item><c>PUT /v1/teams/{id}/profile</c> — update run profile (RunMode, MaxConcurrent, locks, quality gate, decomposition)</item>
///   <item><c>POST /v1/teams/{id}/members</c> — add a member</item>
///   <item><c>GET /v1/teams/{id}/members</c> — list members</item>
///   <item><c>DELETE /v1/teams/{id}/members/{memberId}</c> — remove a member</item>
///   <item><c>POST /v1/teams/{id}/runs</c> — start a run against a team</item>
///   <item><c>GET /v1/runs/{id}</c> — get any run by ID</item>
///   <item><c>GET /v1/runs</c> — list runs with filters</item>
/// </list>
/// </summary>
internal static class TeamRoutes
{
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static async Task<IResult?> RequireTeamAccess(
        HttpContext ctx, TeamInfo team, IWorkspaceService wsSvc, CancellationToken ct)
    {
        if (HttpContextAuthExtensions.IsAdmin(ctx)) return null;
        if (string.IsNullOrEmpty(team.WorkspaceId))
            return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);
        var userId = HttpContextAuthExtensions.GetUserId(ctx) ?? string.Empty;
        if (!await wsSvc.IsMemberAsync(team.WorkspaceId, userId, ct).ConfigureAwait(false))
            return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);
        return null;
    }

    private static async Task<bool> CanUseProjectAsync(HttpContext ctx, string projectId, string workspaceId, CancellationToken ct)
    {
        var projects = ctx.RequestServices.GetRequiredService<IProjectService>();
        var project = InputValidation.IsValidResourceId(projectId) ? await projects.GetAsync(projectId, ct).ConfigureAwait(false) : null;
        return project is not null
            && string.Equals(project.WorkspaceId, workspaceId, StringComparison.Ordinal)
            && await projects.HasAccessAsync(projectId, ctx.GetUserId() ?? string.Empty, ct).ConfigureAwait(false);
    }

    public static void Map(WebApplication app)
    {
        // ── Team CRUD ───────────────────────────────────────────────────

        app.MapPost("/v1/teams", async (CreateTeamRequest req, HttpContext ctx, ITeamRegistry registry, IWorkspaceService wsSvc, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name))
                return Results.BadRequest(new { error = "name is required." });

            var isAdmin = HttpContextAuthExtensions.IsAdmin(ctx);
            var callerId = HttpContextAuthExtensions.GetUserId(ctx) ?? string.Empty;

            // A non-admin may only create a team in a workspace they belong to, and can never
            // spoof the creator — CreatedBy is always the authenticated caller.
            var workspaceId = req.WorkspaceId ?? string.Empty;
            if (!isAdmin)
            {
                if (string.IsNullOrEmpty(workspaceId) ||
                    !await wsSvc.IsMemberAsync(workspaceId, callerId, ct).ConfigureAwait(false))
                    return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);
                if (!string.IsNullOrEmpty(req.ProjectId)
                    && !await CanUseProjectAsync(ctx, req.ProjectId, workspaceId, ct).ConfigureAwait(false))
                    return Results.NotFound(new { error = "There is no such project." });
            }

            var team = new TeamInfo(
                Id: $"team-{Guid.NewGuid():N}",
                WorkspaceId: workspaceId,
                ProjectId: req.ProjectId,
                Name: req.Name,
                Description: req.Description,
                Origin: req.Origin ?? "user",
                CreatedBy: isAdmin ? (req.CreatedBy ?? callerId) : callerId,
                CreatedAt: DateTimeOffset.UtcNow);

            registry.CreateTeam(team);
            return Results.Json(team, s_jsonOptions, statusCode: 201);
        });

        app.MapGet("/v1/teams", async (string? workspaceId, HttpContext ctx, ITeamRegistry registry, IWorkspaceService wsSvc, CancellationToken ct) =>
        {
            if (HttpContextAuthExtensions.IsAdmin(ctx))
                return Results.Json(new { teams = registry.ListTeams(workspaceId) }, s_jsonOptions);

            var callerId = HttpContextAuthExtensions.GetUserId(ctx) ?? string.Empty;

            // A non-admin only sees teams in workspaces they belong to. With a workspace given,
            // check membership; without one, aggregate across their own workspaces.
            if (!string.IsNullOrEmpty(workspaceId))
            {
                if (!await wsSvc.IsMemberAsync(workspaceId, callerId, ct).ConfigureAwait(false))
                    return Results.Json(new { error = "Forbidden." }, statusCode: StatusCodes.Status403Forbidden);
                return Results.Json(new { teams = registry.ListTeams(workspaceId) }, s_jsonOptions);
            }

            var mine = await wsSvc.ListForUserAsync(callerId, ct).ConfigureAwait(false);
            var teams = mine.SelectMany(ws => registry.ListTeams(ws.WorkspaceId)).ToList();
            return Results.Json(new { teams }, s_jsonOptions);
        });

        app.MapGet("/v1/teams/{id}", async (string id, HttpContext ctx, ITeamRegistry registry, IWorkspaceService wsSvc, CancellationToken ct) =>
        {
            var team = registry.GetTeam(id);
            if (team is null) return Results.NotFound(new { error = $"team '{id}' not found" });
            var deny = await RequireTeamAccess(ctx, team, wsSvc, ct).ConfigureAwait(false);
            if (deny is not null) return deny;
            var members = registry.GetTeamMembers(id);
            return Results.Json(new { team, members }, s_jsonOptions);
        });

        app.MapDelete("/v1/teams/{id}", async (string id, HttpContext ctx, ITeamRegistry registry, IWorkspaceService wsSvc, CancellationToken ct) =>
        {
            var team = registry.GetTeam(id);
            if (team is null) return Results.NotFound(new { error = $"team '{id}' not found" });
            var deny = await RequireTeamAccess(ctx, team, wsSvc, ct).ConfigureAwait(false);
            if (deny is not null) return deny;
            // Deleting takes more than membership: the person who made the team, or a workspace admin.
            if (!string.Equals(team.CreatedBy, ctx.GetUserId(), StringComparison.Ordinal)
                && await WorkspaceAuthGuards.RequireWorkspaceManageAsync(ctx, team.WorkspaceId, wsSvc, ct).ConfigureAwait(false) is { } notManager)
                return notManager;
            return registry.RemoveTeam(id)
                ? Results.Ok(new { deleted = true })
                : Results.NotFound(new { error = $"team '{id}' not found" });
        });

        // ── Team run profile ────────────────────────────────────────────
        // Phase 78 Path 2 commit 9 — exposes ITeamRegistry.UpdateTeamRunProfile
        // over HTTP so the inline editor on the Orchestration page can save
        // when the Web frontend runs in remote mode (SOVRANT_RUNTIME_MODE=remote).
        // PATCH-style: any field omitted is left unchanged.
        app.MapPut("/v1/teams/{id}/profile", async (string id, UpdateTeamProfileRequest req, HttpContext ctx, ITeamRegistry registry, IWorkspaceService wsSvc, CancellationToken ct) =>
        {
            var team = registry.GetTeam(id);
            if (team is null) return Results.NotFound(new { error = $"team '{id}' not found" });
            var deny = await RequireTeamAccess(ctx, team, wsSvc, ct).ConfigureAwait(false);
            if (deny is not null) return deny;

            var runMode = team.RunMode;
            if (req.RunMode is not null)
            {
                if (!Enum.TryParse<TeamRunMode>(req.RunMode, ignoreCase: true, out var parsed))
                    return Results.BadRequest(new { error = $"invalid run_mode '{req.RunMode}'" });
                runMode = parsed;
            }

            var decompMode = team.DecompositionMode;
            if (req.DecompositionMode is not null)
            {
                if (!Enum.TryParse<TeamDecompositionMode>(req.DecompositionMode, ignoreCase: true, out var parsed))
                    return Results.BadRequest(new { error = $"invalid decomposition_mode '{req.DecompositionMode}'" });
                decompMode = parsed;
            }

            var profile = new TeamRunProfile(
                RunMode: runMode,
                MaxConcurrent: req.MaxConcurrent ?? team.MaxConcurrent,
                FileLocksEnabled: req.FileLocksEnabled ?? team.FileLocksEnabled,
                QualityGateEnabled: req.QualityGateEnabled ?? team.QualityGateEnabled,
                QualityGateThreshold: req.QualityGateThreshold ?? team.QualityGateThreshold,
                DecompositionMode: decompMode);

            if (!registry.UpdateTeamRunProfile(id, profile))
                return Results.NotFound(new { error = $"team '{id}' not found" });

            var updated = registry.GetTeam(id);
            return Results.Json(new { team = updated }, s_jsonOptions);
        });

        // ── Team members ────────────────────────────────────────────────

        app.MapPost("/v1/teams/{id}/members", async (string id, AddMemberRequest req, HttpContext ctx, ITeamRegistry registry, IWorkspaceService wsSvc, AgentTemplateRegistry templates, CancellationToken ct) =>
        {
            var team = registry.GetTeam(id);
            if (team is null) return Results.NotFound(new { error = $"team '{id}' not found" });
            var deny = await RequireTeamAccess(ctx, team, wsSvc, ct).ConfigureAwait(false);
            if (deny is not null) return deny;

            if (string.IsNullOrWhiteSpace(req.Name))
                return Results.BadRequest(new { error = "name is required." });

            var template = req.Template is { Length: > 0 } made ? templates.TryGet(made) : null;
            var member = new TeamMemberInfo
            {
                Id = $"member-{Guid.NewGuid():N}",
                TeamId = id,
                WorkspaceId = team.WorkspaceId,
                ProjectId = team.ProjectId,
                Name = req.Name,
                Role = Enum.TryParse<AgentRole>(req.Role, ignoreCase: true, out var role) ? role : AgentRole.General,
                Template = req.Template,
                SystemPrompt = req.SystemPrompt ?? template?.SystemPrompt ?? "You are a helpful agent.",
                AllowedTools = template?.AllowedTools is { Count: > 0 } tools ? tools : null,
                CreatedBy = req.CreatedBy ?? ctx.GetUserId() ?? "system",
            };

            registry.RegisterMember(member);
            return Results.Json(new { member_id = member.Id, name = member.Name }, s_jsonOptions, statusCode: 201);
        });

        app.MapGet("/v1/teams/{id}/members", async (string id, HttpContext ctx, ITeamRegistry registry, IWorkspaceService wsSvc, CancellationToken ct) =>
        {
            var team = registry.GetTeam(id);
            if (team is null) return Results.NotFound(new { error = $"team '{id}' not found" });
            var deny = await RequireTeamAccess(ctx, team, wsSvc, ct).ConfigureAwait(false);
            if (deny is not null) return deny;
            var members = registry.GetTeamMembers(id);
            return Results.Json(new { members }, s_jsonOptions);
        });

        app.MapDelete("/v1/teams/{id}/members/{memberId}", async (string id, string memberId, HttpContext ctx, ITeamRegistry registry, IWorkspaceService wsSvc, CancellationToken ct) =>
        {
            var team = registry.GetTeam(id);
            if (team is null) return Results.NotFound(new { error = $"team '{id}' not found" });
            var deny = await RequireTeamAccess(ctx, team, wsSvc, ct).ConfigureAwait(false);
            if (deny is not null) return deny;
            return registry.GetTeamMembers(id).Any(m => m.Id == memberId) && registry.RemoveMember(memberId)
                ? Results.Ok(new { deleted = true })
                : Results.NotFound(new { error = $"there is no member '{memberId}' in this team" });
        });

        // ── Team runs ───────────────────────────────────────────────────

        app.MapPost("/v1/teams/{id}/runs", async (
            string id,
            TeamRunRequest req,
            HttpContext ctx,
            ITeamRegistry registry,
            IAgentOrchestrator orchestrator,
            IWorkspaceService wsSvc,
            CancellationToken ct) =>
        {
            var team = registry.GetTeam(id);
            if (team is null) return Results.NotFound(new { error = $"team '{id}' not found" });
            var deny = await RequireTeamAccess(ctx, team, wsSvc, ct).ConfigureAwait(false);
            if (deny is not null) return deny;

            if (string.IsNullOrWhiteSpace(req.Goal))
                return Results.BadRequest(new { error = "goal is required." });

            // The run is attributed to the authenticated caller; a non-admin cannot spoof user_id.
            var runUserId = HttpContextAuthExtensions.IsAdmin(ctx)
                ? (req.UserId ?? team.CreatedBy)
                : (HttpContextAuthExtensions.GetUserId(ctx) ?? team.CreatedBy);

            var projectId = string.IsNullOrEmpty(req.ProjectId) ? team.ProjectId : req.ProjectId;
            if (!string.IsNullOrEmpty(req.ProjectId) && !HttpContextAuthExtensions.IsAdmin(ctx)
                && !await CanUseProjectAsync(ctx, req.ProjectId, team.WorkspaceId, ct).ConfigureAwait(false))
                return Results.NotFound(new { error = "There is no such project." });

            var request = new EnsembleRunRequest
            {
                Goal = req.Goal,
                FolderId = req.FolderId,
                TeamId = id,
                WorkspaceId = team.WorkspaceId,
                ProjectId = projectId,
                UserId = runUserId,
                Decompose = req.Decompose,
                LockFiles = req.LockFiles,
                QualityGate = req.QualityGate,
                MaxParallel = req.MaxParallel,
            };

            var result = await orchestrator.RunAsync(request, ct);
            return Results.Json(new
            {
                run_id = result.RunId,
                status = result.SwarmResult.Status.ToString(),
                output = result.SwarmResult.CombinedOutput,
                tokens_used = result.SwarmResult.TotalTokensUsed,
            }, s_jsonOptions);
        });

        // ── Run queries (any kind) ──────────────────────────────────────

        app.MapGet("/v1/runs/{id}", async (string id, HttpContext ctx, IAgentRunStore store, IWorkspaceService wsSvc, CancellationToken ct) =>
        {
            var run = await store.GetAsync(id, ct);
            if (run is null)
                return Results.NotFound(new { error = $"run '{id}' not found" });

            // A non-admin may read a run only if it is theirs or belongs to a workspace they are in.
            if (!HttpContextAuthExtensions.IsAdmin(ctx))
            {
                var callerId = HttpContextAuthExtensions.GetUserId(ctx) ?? string.Empty;
                var allowed = string.Equals(run.UserId, callerId, StringComparison.Ordinal)
                    || (!string.IsNullOrEmpty(run.WorkspaceId)
                        && await wsSvc.IsMemberAsync(run.WorkspaceId, callerId, ct).ConfigureAwait(false));
                if (!allowed)
                    return Results.NotFound(new { error = $"run '{id}' not found" });
            }

            return Results.Json(run, s_jsonOptions);
        });

        app.MapGet("/v1/runs", async (
            string? workspaceId,
            string? userId,
            string? teamId,
            string? kind,
            string? status,
            string? memberId,
            string? projectId,
            int? limit,
            HttpContext ctx,
            IAgentRunStore store,
            CancellationToken ct) =>
        {
            // Non-admin callers can only list their own runs.
            if (!HttpContextAuthExtensions.IsAdmin(ctx))
                userId = HttpContextAuthExtensions.GetUserId(ctx);

            var filter = new AgentRunFilter(
                WorkspaceId: workspaceId,
                UserId: userId,
                TeamId: teamId,
                Kind: kind,
                Status: status,
                MemberId: memberId,
                ProjectId: projectId);
            var runs = await store.ListAsync(filter, limit ?? 50, ct);
            return Results.Json(new { runs }, s_jsonOptions);
        });
    }

    // ── Request DTOs ────────────────────────────────────────────────────

    public sealed record CreateTeamRequest(
        string Name,
        string? Description = null,
        string? WorkspaceId = null,
        string? ProjectId = null,
        string? Origin = null,
        string? CreatedBy = null);

    public sealed record AddMemberRequest(
        string Name,
        string? Role = null,
        string? Template = null,
        string? SystemPrompt = null,
        string? CreatedBy = null);

    public sealed record TeamRunRequest(
        string Goal,
        string? UserId = null,
        bool? Decompose = null,
        bool? LockFiles = null,
        bool? QualityGate = null,
        int? MaxParallel = null,
        string? ProjectId = null,
        string? FolderId = null);

    /// <summary>
    /// Phase 78 Path 2 commit 9 — partial update for a team's run profile.
    /// Any field omitted (left null) keeps its current value. Enum fields
    /// are case-insensitive strings; invalid values produce a 400.
    /// JsonPropertyName attributes explicitly bind snake_case inputs so the
    /// request format matches the snake_case response format the rest of the
    /// route file produces.
    /// </summary>
    public sealed record UpdateTeamProfileRequest(
        [property: JsonPropertyName("run_mode")] string? RunMode = null,
        [property: JsonPropertyName("max_concurrent")] int? MaxConcurrent = null,
        [property: JsonPropertyName("file_locks_enabled")] bool? FileLocksEnabled = null,
        [property: JsonPropertyName("quality_gate_enabled")] bool? QualityGateEnabled = null,
        [property: JsonPropertyName("quality_gate_threshold")] int? QualityGateThreshold = null,
        [property: JsonPropertyName("decomposition_mode")] string? DecompositionMode = null);
}
