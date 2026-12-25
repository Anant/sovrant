using Microsoft.Extensions.Logging;
using Sovrant.Agents.Coordination;
using Sovrant.Agents.Swarm;
using Sovrant.Agents.Teams;
using Sovrant.Runtime.Storage;

namespace Sovrant.Agents.Orchestration;

/// <summary>
/// Phase 52 — unified agent orchestration engine. Merges the public surface
/// of <see cref="SwarmOrchestrator"/> and the delegation path of
/// <c>TeamDelegateTool</c> into one engine with opt-in feature flags.
///
/// Three creation modes:
/// <list type="number">
///   <item>One pre-existing team: members come from <see cref="ITeamRegistry"/></item>
///   <item>Multiple teams: <see cref="EnsembleSelector"/> routes tasks to best-fit team members</item>
///   <item>Engine-decided: <see cref="ISwarmDecomposer"/> builds a plan, ephemeral workers from templates</item>
/// </list>
///
/// The heavy machinery — DAG decomposition, file locking, wave scheduling,
/// quality gate — is opt-in via request flags. A simple delegation runs
/// through the same engine with all flags off.
/// </summary>
public sealed partial class AgentOrchestrator : IAgentOrchestrator
{
    [LoggerMessage(Level = LogLevel.Information, Message = "AgentOrchestrator: starting run {RunId} mode={Mode} for goal '{Goal}'")]
    private static partial void LogRunStart(ILogger logger, string runId, string mode, string goal);

    [LoggerMessage(Level = LogLevel.Information, Message = "AgentOrchestrator: run {RunId} completed with status {Status}")]
    private static partial void LogRunComplete(ILogger logger, string runId, SwarmStatus status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "AgentOrchestrator: run {RunId} failed: {Error}")]
    private static partial void LogRunFailed(ILogger logger, string runId, string error);

    private readonly ISwarmOrchestrator _swarmOrchestrator;
    private readonly ISwarmDecomposer _decomposer;
    private readonly ITeamRegistry _teamRegistry;
    private readonly IAgentRunStore _runStore;
    private readonly ISwarmQualityGate _qualityGate;
    private readonly SwarmConfig _swarmConfig;
    private readonly IPMCoordinator? _pmCoordinator;
    private readonly Sovrant.Runtime.Session.RunConversationService? _conversations;
    private readonly ILogger<AgentOrchestrator> _logger;

    public AgentOrchestrator(
        ISwarmOrchestrator swarmOrchestrator,
        ISwarmDecomposer decomposer,
        ITeamRegistry teamRegistry,
        IAgentRunStore runStore,
        ISwarmQualityGate qualityGate,
        SwarmConfig swarmConfig,
        ILogger<AgentOrchestrator> logger,
        IPMCoordinator? pmCoordinator = null,
        Sovrant.Runtime.Session.ISessionStore? sessionStore = null,
        Sovrant.Runtime.Session.ISessionFolderStore? folderStore = null)
    {
        ArgumentNullException.ThrowIfNull(swarmOrchestrator);
        ArgumentNullException.ThrowIfNull(decomposer);
        ArgumentNullException.ThrowIfNull(teamRegistry);
        ArgumentNullException.ThrowIfNull(runStore);
        ArgumentNullException.ThrowIfNull(qualityGate);
        ArgumentNullException.ThrowIfNull(swarmConfig);
        ArgumentNullException.ThrowIfNull(logger);
        _swarmOrchestrator = swarmOrchestrator;
        _decomposer = decomposer;
        _teamRegistry = teamRegistry;
        _runStore = runStore;
        _qualityGate = qualityGate;
        _swarmConfig = swarmConfig;
        _pmCoordinator = pmCoordinator;
        _conversations = sessionStore is null ? null : new Sovrant.Runtime.Session.RunConversationService(sessionStore, folderStore);
        _logger = logger;
    }

    public async Task<EnsembleRunResult> RunAsync(EnsembleRunRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var runId = $"run-{Guid.NewGuid():N}";
        var mode = ResolveMode(request);
        var teamId = ResolveTeamId(request);

        LogRunStart(_logger, runId, mode, request.Goal);

        // ── Record run in the unified ledger ────────────────────────────
        await _runStore.CreateAsync(new AgentRunRecord(
            RunId: runId,
            ParentRunId: request.ParentRunId,
            TeamId: teamId,
            MemberId: null,
            WorkspaceId: request.WorkspaceId,
            ProjectId: request.ProjectId,
            UserId: request.UserId,
            Kind: mode switch
            {
                "delegation" => "delegation",
                "team" or "multi-team" => "delegation",
                _ => "swarm-task",
            },
            Status: "running",
            StartedAt: DateTimeOffset.UtcNow,
            SessionId: await ResolveConversationAsync(request, runId, mode, ct).ConfigureAwait(false)), ct).ConfigureAwait(false);
        var ownConversation = request.SessionId is null
            && Sovrant.Runtime.Conversation.TurnContext.Current is null
            && _conversations is not null;

        try
        {
            // ── Load team run profile (if this run is team-scoped) ──────
            var teamProfile = teamId is not null ? _teamRegistry.GetTeam(teamId) : null;

            // ── Resolve plan ────────────────────────────────────────────
            // Decomposition precedence: explicit request > team profile > engine default.
            bool shouldDecompose;
            if (request.Decompose.HasValue)
                shouldDecompose = request.Decompose.Value;
            else if (request.Plan is not null)
                shouldDecompose = false;
            else if (teamProfile is not null)
                shouldDecompose = teamProfile.DecompositionMode != TeamDecompositionMode.Off;
            else
                shouldDecompose = true;

            SwarmPlan plan;

            if (request.Plan is not null)
            {
                plan = new SwarmPlan
                {
                    Id = runId,
                    OriginalPrompt = request.Goal,
                    Tasks = request.Plan,
                    WaveCount = (request.Plan.Count > 0 ? request.Plan.Max(t => t.Wave) + 1 : 1),
                    TeamId = teamId,
                };
            }
            else if (shouldDecompose)
            {
                plan = await _decomposer.DecomposeAsync(request.Goal, _swarmConfig, ct).ConfigureAwait(false);
                plan.TeamId = teamId;

                // Phase 78 Path 2 commit 6 — role-aware dispatch.
                // The decomposer suggests agent templates from its own catalog,
                // but a RoleAware team wants each decomposed task routed to the
                // best-fit team member by role/template/tool overlap. Overwrite
                // the suggested template with the matched member's Name so the
                // SwarmOrchestrator's team-member lookup (which keys on Name)
                // resolves to the right person.
                if (teamProfile?.DecompositionMode == TeamDecompositionMode.RoleAware)
                {
                    var assignments = EnsembleSelector.SelectMembers(
                        plan.Tasks.ToList(), TeamIdsOf(request), _teamRegistry);
                    foreach (var node in plan.Tasks)
                    {
                        if (assignments.TryGetValue(node.Id, out var member) && member is not null)
                        {
                            node.AgentTemplate = member.Name;
                            node.MemberId = member.Id;
                        }
                    }
                }
            }
            else if (TeamIdsOf(request).SelectMany(_teamRegistry.GetTeamMembers).ToList() is { Count: > 0 } members)
            {
                plan = MemberPlan(runId, request.Goal, teamId, members,
                    oneByOne: teamProfile?.RunMode == TeamRunMode.Sequential);
            }
            else
            {
                // Single-task plan wrapping the goal (delegation mode)
                plan = new SwarmPlan
                {
                    Id = runId,
                    OriginalPrompt = request.Goal,
                    Tasks = [new SwarmTaskNode
                    {
                        Id = "task-01",
                        Description = request.Goal,
                        Wave = 0,
                    }],
                    WaveCount = 1,
                    TeamId = teamId,
                };
            }

            // ── Build effective config ──────────────────────────────────
            // Precedence for each flag: explicit request > team profile > engine/global default.
            var isSingleTask = plan.Tasks.Count <= 1;

            var maxConcurrent = request.MaxParallel
                ?? (teamProfile is not null
                    ? (teamProfile.RunMode == TeamRunMode.Sequential ? 1 : teamProfile.MaxConcurrent)
                    : (isSingleTask ? 1 : _swarmConfig.MaxConcurrent));

            var qualityGate = request.QualityGate
                ?? teamProfile?.QualityGateEnabled
                ?? !isSingleTask;

            var lockFiles = request.LockFiles
                ?? teamProfile?.FileLocksEnabled
                ?? _swarmConfig.FileLocksEnabled;

            var qualityGateThreshold = teamProfile?.QualityGateThreshold ?? _swarmConfig.QualityGateThreshold;

            var effectiveConfig = new SwarmConfig
            {
                Enabled = true,
                MaxConcurrent = maxConcurrent,
                MaxTokenBudget = _swarmConfig.MaxTokenBudget,
                MaxRetries = _swarmConfig.MaxRetries,
                QualityGateEnabled = qualityGate,
                QualityGateThreshold = qualityGateThreshold,
                FileLocksEnabled = lockFiles,
                TaskTimeoutSeconds = _swarmConfig.TaskTimeoutSeconds,
                DecomposerLevel = _swarmConfig.DecomposerLevel,
                WorkerLevel = _swarmConfig.WorkerLevel,
                TemplateOverrides = _swarmConfig.TemplateOverrides,
                AllowedMcpServers = _swarmConfig.AllowedMcpServers,
                Federation = _swarmConfig.Federation,
                Permissions = request.Permissions,
            };

            var swarmContext = new SwarmExecutionContext(
                UserId: request.UserId,
                WorkspaceId: request.WorkspaceId,
                ProjectId: request.ProjectId);

            // ── Execute via SwarmOrchestrator ────────────────────────────
            var result = await _swarmOrchestrator.ExecuteAsync(
                plan, effectiveConfig, request.OnEvent, swarmContext, ct).ConfigureAwait(false);

            // ── Quality-gate review + one-shot retry ────────────────────
            // Phase 78 Path 2 — if the effective config opts into the gate
            // and the run actually produced output, we ask the reviewer for
            // a verdict. A sub-threshold score triggers exactly one retry:
            // tasks are reset to Pending, ExecuteAsync runs again, and the
            // second verdict becomes the authoritative one.
            if (effectiveConfig.QualityGateEnabled && result.Status == SwarmStatus.Completed)
            {
                result = await RunQualityGateAsync(
                    plan, effectiveConfig, request, swarmContext, result, runId, ct).ConfigureAwait(false);
            }

            // ── Phase 57: Inter-group coordination via PM agents ────────
            if (request.EnableCoordination == true && _pmCoordinator is not null && teamId is not null)
            {
                try
                {
                    await _pmCoordinator.BroadcastFromGroupAsync(teamId, ct).ConfigureAwait(false);
                }
                finally
                {
                    _pmCoordinator.UnregisterGroup(teamId);
                }
            }

            // ── Update run ledger ───────────────────────────────────────
            var statusStr = result.Status switch
            {
                SwarmStatus.Completed => "succeeded",
                SwarmStatus.Failed => "failed",
                SwarmStatus.Cancelled => "cancelled",
                _ => "succeeded",
            };
            await _runStore.UpdateStatusAsync(
                runId, statusStr,
                // Without a split between the two, the total goes under input.
                result.InputTokens > 0 ? result.InputTokens : result.TotalTokensUsed, result.OutputTokens, result.CostUsd,
                CancellationToken.None).ConfigureAwait(false);

            LogRunComplete(_logger, runId, result.Status);

            if (ownConversation)
                await _conversations!.CompleteAsync(runId, request.UserId, KindLabel(mode),
                    result.Status == SwarmStatus.Completed, result.CombinedOutput, result.Duration, ct).ConfigureAwait(false);

            // ── Publish team if requested ───────────────────────────────
            string? publishedTeamId = null;
            if (request.PublishTeamOnComplete && result.Status == SwarmStatus.Completed)
            {
                publishedTeamId = PublishEphemeralTeam(request, plan, runId);
            }

            return new EnsembleRunResult
            {
                RunId = runId,
                SwarmResult = result,
                TeamId = teamId,
                PublishedTeamId = publishedTeamId,
            };
        }
        catch (Exception ex)
        {
            // Written even when ct is cancelled, or a stopped run would be listed as running for ever.
            LogRunFailed(_logger, runId, ex.Message);
            await _runStore.UpdateStatusAsync(runId, ex is OperationCanceledException ? "cancelled" : "failed",
                ct: CancellationToken.None).ConfigureAwait(false);
            if (ownConversation)
                await _conversations!.CompleteAsync(runId, request.UserId, KindLabel(mode), succeeded: false,
                    ex is OperationCanceledException ? "The run was stopped." : ex.Message, ct: CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Phase 133 — the conversation this run belongs to: the one the caller named,
    /// else the chat whose turn launched it, else (outside chat) a new conversation
    /// of its own whose id is the run id. Null only when no session store is wired.
    /// </summary>
    private async Task<string?> ResolveConversationAsync(EnsembleRunRequest request, string runId, string mode, CancellationToken ct)
    {
        if (request.SessionId is { } explicitId)
            return explicitId;
        if (Sovrant.Runtime.Conversation.TurnContext.Current?.SessionId is { } turnSession)
            return turnSession;
        if (_conversations is null)
            return null;
        return await _conversations.StartAsync(runId, request.UserId, KindLabel(mode), request.Goal, request.ProjectId, request.FolderId, ct).ConfigureAwait(false)
            ? runId
            : null;
    }

    private static string KindLabel(string mode) =>
        mode is "delegation" or "team" or "multi-team" ? "Team run" : "Swarm";

    private async Task<SwarmResult> RunQualityGateAsync(
        SwarmPlan plan,
        SwarmConfig config,
        EnsembleRunRequest request,
        SwarmExecutionContext swarmContext,
        SwarmResult initialResult,
        string runId,
        CancellationToken ct)
    {
        request.OnEvent?.Invoke(new SwarmEvent.QualityGateStarted(runId));

        var verdict = await _qualityGate.ReviewAsync(
            runId, request.Goal, initialResult.CombinedOutput, ct).ConfigureAwait(false);

        request.OnEvent?.Invoke(new SwarmEvent.QualityGateCompleted(runId, verdict));

        // A review that failed says nothing about the work, so it is no reason to do it all again.
        if (verdict.Score >= config.QualityGateThreshold || SwarmQualityGate.IsNoVerdict(verdict))
        {
            initialResult.QualityGate = verdict;
            return initialResult;
        }

        // Sub-threshold: reset tasks and re-execute once.
        foreach (var node in plan.Tasks)
        {
            node.Status = SwarmTaskStatus.Pending;
            node.Output = null;
            node.Error = null;
            node.RetryCount = 0;
            node.TokensUsed = 0;
        }
        plan.ReviewFeedback = verdict.Feedback;

        var retryResult = await _swarmOrchestrator.ExecuteAsync(
            plan, config, request.OnEvent, swarmContext, ct).ConfigureAwait(false);

        // The first attempt was paid for too.
        retryResult.TotalTokensUsed += initialResult.TotalTokensUsed;
        retryResult.InputTokens += initialResult.InputTokens;
        retryResult.OutputTokens += initialResult.OutputTokens;
        if (initialResult.CostUsd is { } firstCost)
            retryResult.CostUsd = (retryResult.CostUsd ?? 0) + firstCost;

        if (retryResult.Status != SwarmStatus.Completed)
        {
            retryResult.QualityGate = verdict;
            return retryResult;
        }

        request.OnEvent?.Invoke(new SwarmEvent.QualityGateStarted(runId));

        var secondVerdict = await _qualityGate.ReviewAsync(
            runId, request.Goal, retryResult.CombinedOutput, ct).ConfigureAwait(false);

        request.OnEvent?.Invoke(new SwarmEvent.QualityGateCompleted(runId, secondVerdict));

        retryResult.QualityGate = secondVerdict;
        return retryResult;
    }

    private static string ResolveMode(EnsembleRunRequest request)
    {
        if (request.TeamIds is { Count: > 1 }) return "multi-team";
        if (request.TeamId is not null || request.TeamIds is { Count: 1 }) return "team";
        if (request.Plan is not null) return "delegation";
        return "swarm";
    }

    private static string? ResolveTeamId(EnsembleRunRequest request)
    {
        if (request.TeamId is not null) return request.TeamId;
        if (request.TeamIds is { Count: > 0 }) return request.TeamIds[0];
        return null;
    }

    private static IReadOnlyList<string> TeamIdsOf(EnsembleRunRequest request) =>
        request.TeamId is not null ? [request.TeamId] : request.TeamIds ?? [];

    /// <summary>
    /// A team that doesn't split the goal: every member works on it in their own role. All at once, or one by one with each
    /// building on what the member before them did.
    /// </summary>
    private static SwarmPlan MemberPlan(string runId, string goal, string? teamId, List<TeamMemberInfo> members, bool oneByOne) => new()
    {
        Id = runId,
        OriginalPrompt = goal,
        TeamId = teamId,
        WaveCount = oneByOne ? members.Count : 1,
        Tasks = members.Select((m, i) => new SwarmTaskNode
        {
            Id = $"task-{i + 1:D2}",
            Description = members.Count == 1 ? goal : $"As {m.Name}, do the part of this that fits your role: {goal}",
            AgentTemplate = m.Name,
            MemberId = m.Id,
            Wave = oneByOne ? i : 0,
            Dependencies = oneByOne && i > 0 ? [$"task-{i:D2}"] : [],
        }).ToList(),
    };

    private string? PublishEphemeralTeam(EnsembleRunRequest request, SwarmPlan plan, string runId)
    {
        var teamId = $"team-{Guid.NewGuid():N}";
        var team = new TeamInfo(
            Id: teamId,
            WorkspaceId: request.WorkspaceId,
            ProjectId: request.ProjectId,
            Name: $"swarm-{runId[..12]}",
            Description: $"Auto-published from swarm run: {request.Goal}",
            Origin: "swarm-published",
            CreatedBy: request.UserId,
            CreatedAt: DateTimeOffset.UtcNow);

        _teamRegistry.CreateTeam(team);

        foreach (var task in plan.Tasks)
        {
            var member = new TeamMemberInfo
            {
                Id = $"member-{Guid.NewGuid():N}",
                TeamId = teamId,
                WorkspaceId = request.WorkspaceId,
                ProjectId = request.ProjectId,
                Name = task.AgentTemplate ?? $"worker-{task.Id}",
                Role = Models.AgentRole.Coder,
                Template = task.AgentTemplate,
                SystemPrompt = task.Description,
                CreatedBy = request.UserId,
            };
            _teamRegistry.RegisterMember(member);
        }

        return teamId;
    }
}
