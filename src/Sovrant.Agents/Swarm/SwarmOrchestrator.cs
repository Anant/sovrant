using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sovrant.Agents.Models;
using Sovrant.Agents.Shared;
using Sovrant.Agents.Swarm.Bus;
using Sovrant.Agents.Teams;
using Sovrant.Agents.Templates;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Tools;

namespace Sovrant.Agents.Swarm;

/// <summary>
/// Core swarm engine. Executes a <see cref="SwarmPlan"/> wave-by-wave with concurrency control,
/// file locking, token budget tracking, retry logic, and event emission.
/// </summary>
public sealed partial class SwarmOrchestrator : ISwarmOrchestrator
{
    private readonly SovrantAgentFactory _factory;
    private readonly AgentTemplateRegistry _templates;
    private readonly ITeamRegistry _teamRegistry;
    private readonly IFileLockManager _fileLockManager;
    private readonly SwarmStateTracker _stateTracker;
    private readonly SwarmSession _session;
    private readonly IToolRegistry _toolRegistry;
    private readonly WorkspaceContext _workspace;
    private readonly ILogger<SwarmOrchestrator> _logger;
    private readonly OpenClawBusClient? _busClient;
    private readonly McpClientRegistry? _mcpRegistry;

    [LoggerMessage(Level = LogLevel.Information, Message = "Starting swarm '{SwarmId}' — {TaskCount} tasks, {WaveCount} waves")]
    private static partial void LogSwarmStart(ILogger logger, string swarmId, int taskCount, int waveCount);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Executing wave {Wave} with {TaskCount} tasks")]
    private static partial void LogWaveStart(ILogger logger, int wave, int taskCount);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Task '{TaskId}' started on agent '{AgentName}'")]
    private static partial void LogTaskStart(ILogger logger, string taskId, string agentName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Task '{TaskId}' completed ({TokensUsed} tokens)")]
    private static partial void LogTaskComplete(ILogger logger, string taskId, int tokensUsed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Task '{TaskId}' failed (attempt {Attempt}): {Error}")]
    private static partial void LogTaskFailed(ILogger logger, string taskId, int attempt, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Task '{TaskId}' blocked — file '{FilePath}' locked by '{HeldBy}'")]
    private static partial void LogFileConflict(ILogger logger, string taskId, string filePath, string heldBy);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Token budget exceeded for swarm '{SwarmId}': {Used}/{Limit}")]
    private static partial void LogBudgetExceeded(ILogger logger, string swarmId, int used, int limit);

    [LoggerMessage(Level = LogLevel.Information, Message = "Swarm '{SwarmId}' completed with status '{Status}' in {DurationMs}ms")]
    private static partial void LogSwarmComplete(ILogger logger, string swarmId, SwarmStatus status, long durationMs);

    public SwarmOrchestrator(
        SovrantAgentFactory factory,
        AgentTemplateRegistry templates,
        ITeamRegistry teamRegistry,
        IFileLockManager fileLockManager,
        SwarmStateTracker stateTracker,
        SwarmSession session,
        IToolRegistry toolRegistry,
        WorkspaceContext workspace,
        ILogger<SwarmOrchestrator> logger,
        OpenClawBusClient? busClient = null,
        McpClientRegistry? mcpRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(teamRegistry);
        ArgumentNullException.ThrowIfNull(fileLockManager);
        ArgumentNullException.ThrowIfNull(stateTracker);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(toolRegistry);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(logger);
        _factory = factory;
        _templates = templates;
        _teamRegistry = teamRegistry;
        _fileLockManager = fileLockManager;
        _stateTracker = stateTracker;
        _session = session;
        _toolRegistry = toolRegistry;
        _workspace = workspace;
        _logger = logger;
        _busClient = busClient;
        _mcpRegistry = mcpRegistry;
    }

    /// <summary>
    /// Executes a swarm plan end-to-end. Emits events via <paramref name="onEvent"/> callback.
    /// </summary>
    /// <param name="plan">The decomposed plan to execute.</param>
    /// <param name="config">Swarm configuration.</param>
    /// <param name="onEvent">Optional event callback (used by SSE streaming).</param>
    /// <param name="executionContext">
    /// Identifies the user / workspace / project that owns this run. Every
    /// persisted swarm event is stamped with the workspace and project IDs
    /// from this context, which is what enables per-workspace and per-project
    /// queries on the <c>swarm_events</c> table. Pass <c>null</c> from CLI
    /// callers that don't have a workspace context yet.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    public async Task<SwarmResult> ExecuteAsync(
        SwarmPlan plan,
        SwarmConfig config,
        Action<SwarmEvent>? onEvent = null,
        SwarmExecutionContext? executionContext = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(config);

        var sw = Stopwatch.StartNew();
        var tokenCounter = new TokenCounter();
        var swarmContext = executionContext ?? SwarmExecutionContext.Empty;

        // Resolve the artifact directory for this swarm's outputs.
        // Phase 53: uses scoped store when available, falls back to legacy layout.
        var artifactsDir = await _workspace.GetArtifactsDirectoryAsync(ct).ConfigureAwait(false);

        var result = new SwarmResult
        {
            SwarmId = plan.Id,
            Status = SwarmStatus.Executing,
            Tasks = plan.Tasks,
            UserId = swarmContext.UserId,
        };

        _stateTracker.Update(plan.Id, result);

        LogSwarmStart(_logger, plan.Id, plan.Tasks.Count, plan.WaveCount);
        await EmitAsync(new SwarmEvent.PlanCreated(plan.Id, plan.Tasks.Count, plan.WaveCount), onEvent, swarmContext, ct, config, plan.Id).ConfigureAwait(false);

        var maxConcurrent = Math.Max(1, config.MaxConcurrent);
        var semaphore = new SemaphoreSlim(maxConcurrent, maxConcurrent);
        try
        {

            for (var wave = 0; wave < plan.WaveCount; wave++)
            {
                ct.ThrowIfCancellationRequested();

                var waveTasks = plan.GetWave(wave);
                LogWaveStart(_logger, wave, waveTasks.Count);

                var execTasks = new List<Task>(waveTasks.Count);

                foreach (var node in waveTasks)
                {
                    // Skip tasks whose dependencies failed
                    if (HasFailedDependency(node, plan.Tasks))
                    {
                        node.Status = SwarmTaskStatus.Cancelled;
                        node.Error = "Cancelled — a task it depends on did not finish.";
                        continue;
                    }

#pragma warning disable CA2025 // Semaphore is disposed after Task.WhenAll ensures all tasks complete
                    execTasks.Add(ExecuteTaskAsync(node, plan, config, semaphore, tokenCounter, artifactsDir, onEvent, swarmContext, ct));
#pragma warning restore CA2025
                }

                await Task.WhenAll(execTasks).ConfigureAwait(false);

                // Tasks that wanted a file another one was changing: that one is done now, so they go one at a time.
                foreach (var node in waveTasks.Where(t => t.Status == SwarmTaskStatus.Blocked).ToList())
                {
                    node.Status = SwarmTaskStatus.Pending;
                    node.Error = null;
                    await ExecuteTaskAsync(node, plan, config, semaphore, tokenCounter, artifactsDir, onEvent, swarmContext, ct).ConfigureAwait(false);
                }

                // Phase 57 — emit WaveCompleted event
                var waveCompleted = waveTasks.Count(t => t.Status == SwarmTaskStatus.Completed);
                var waveFailed = waveTasks.Count(t => t.Status is SwarmTaskStatus.Failed or SwarmTaskStatus.Blocked);
                await EmitAsync(
                    new SwarmEvent.WaveCompleted(plan.Id, wave, waveCompleted, waveFailed),
                    onEvent, swarmContext, ct, config, plan.Id).ConfigureAwait(false);

                // Check budget after each wave
                if (tokenCounter.Value > config.MaxTokenBudget)
                {
                    LogBudgetExceeded(_logger, plan.Id, tokenCounter.Value, config.MaxTokenBudget);
                    await EmitAsync(new SwarmEvent.BudgetExceeded(plan.Id, tokenCounter.Value, config.MaxTokenBudget), onEvent, swarmContext, ct, config, plan.Id).ConfigureAwait(false);

                    // Cancel remaining waves
                    CancelRemainingTasks(plan.Tasks, wave + 1);
                    break;
                }
            }

            // Build combined output
            result.CombinedOutput = BuildCombinedOutput(plan.Tasks);
            tokenCounter.CopyTo(result);
            result.Duration = sw.Elapsed;

            // Complete only when every task is: one that failed, or never ran, leaves the goal unfinished.
            result.Status = plan.Tasks.All(t => t.Status == SwarmTaskStatus.Completed)
                ? SwarmStatus.Completed
                : SwarmStatus.Failed;

            _stateTracker.Update(plan.Id, result);
        }
        catch (OperationCanceledException)
        {
            // Mark any still-running tasks as cancelled so status is accurate.
            foreach (var task in plan.Tasks)
            {
                if (task.Status is SwarmTaskStatus.Running or SwarmTaskStatus.Pending)
                    task.Status = SwarmTaskStatus.Cancelled;
            }
            result.Status = SwarmStatus.Cancelled;
            tokenCounter.CopyTo(result);
            result.Duration = sw.Elapsed;
            _stateTracker.Update(plan.Id, result);
            throw; // The caller knows whether this was a time limit or someone pressing Stop.
        }
        finally
        {
            // Only this swarm's locks: others may be running.
            foreach (var node in plan.Tasks)
                _fileLockManager.ReleaseAll(LockOwner(plan, node));
            semaphore.Dispose();

            sw.Stop();
            LogSwarmComplete(_logger, plan.Id, result.Status, sw.ElapsedMilliseconds);
            await EmitAsync(
                new SwarmEvent.SwarmCompleted(plan.Id, result.Status, result.TotalTokensUsed, sw.Elapsed.TotalSeconds),
                onEvent, swarmContext, CancellationToken.None, config, plan.Id).ConfigureAwait(false);
        }

        return result;
    }

    private async Task ExecuteTaskAsync(
        SwarmTaskNode node,
        SwarmPlan plan,
        SwarmConfig config,
        SemaphoreSlim semaphore,
        TokenCounter tokenCounter,
        string artifactsDir,
        Action<SwarmEvent>? onEvent,
        SwarmExecutionContext swarmContext,
        CancellationToken ct)
    {
        await semaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ExecuteTaskCoreAsync(node, plan, config, tokenCounter, artifactsDir, onEvent, swarmContext, ct).ConfigureAwait(false);
        }
        finally
        {
            semaphore.Release();
            _fileLockManager.ReleaseAll(LockOwner(plan, node));
        }
    }

    private async Task ExecuteTaskCoreAsync(
        SwarmTaskNode node,
        SwarmPlan plan,
        SwarmConfig config,
        TokenCounter tokenCounter,
        string artifactsDir,
        Action<SwarmEvent>? onEvent,
        SwarmExecutionContext swarmContext,
        CancellationToken ct)
    {
        var agentName = ResolveAgentName(node, config);

        // Acquire file locks (skipped when disabled on this run's config).
        if (config.FileLocksEnabled)
        {
            var owner = LockOwner(plan, node);
            foreach (var file in node.FilesToModify.SelectMany(f => LockPaths(f, artifactsDir)))
            {
                if (_fileLockManager.IsLockedByOther(file, owner) || !_fileLockManager.TryAcquire(file, owner))
                {
                    var holder = _fileLockManager.GetHolder(file) ?? "unknown";
                    // Look up the holder's agent name from the plan; another swarm's task isn't in it.
                    var holderNode = plan.Tasks.FirstOrDefault(t => LockOwner(plan, t) == holder);
                    var holderTaskId = holderNode?.Id ?? holder;
                    var holderAgentName = holderNode is not null ? ResolveAgentName(holderNode, config) : holderTaskId;

                    LogFileConflict(_logger, node.Id, file, holderTaskId);
                    await EmitAsync(new SwarmEvent.FileConflict(plan.Id, node.Id, agentName, file, holderTaskId, holderAgentName), onEvent, swarmContext, ct, config, plan.Id).ConfigureAwait(false);

                    node.Status = SwarmTaskStatus.Blocked;
                    node.Error = $"File '{file}' locked by task '{holderTaskId}'.";
                    return;
                }
            }
        }
        node.Status = SwarmTaskStatus.Running;
        LogTaskStart(_logger, node.Id, agentName);
        await EmitAsync(new SwarmEvent.TaskStarted(plan.Id, node.Id, agentName, node.Description, node.Wave), onEvent, swarmContext, ct, config, plan.Id).ConfigureAwait(false);

        var attempt = 0;
        while (attempt <= config.MaxRetries)
        {
            try
            {
                var agent = CreateAgent(node, plan, config);
                var prompt = BuildTaskPrompt(node, plan, artifactsDir);

                using var taskCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                taskCts.CancelAfter(TimeSpan.FromSeconds(config.TaskTimeoutSeconds));

                var agentTask = AgentTask.Create(prompt, agentName);
                var result = await agent.HandleAsync(agentTask, taskCts.Token).ConfigureAwait(false);

                // The budget counts what went in and came out once, as a rough estimate. What the agents report is higher,
                // because each request of a turn sends the conversation again.
                var estimatedTokens = (prompt.Length + result.Output.Length) / 4;
                tokenCounter.Add(result, estimatedTokens);
                node.TokensUsed += result.InputTokens + result.OutputTokens is > 0 and var reported ? reported : estimatedTokens;

                if (result.Success)
                {
                    node.Status = SwarmTaskStatus.Completed;
                    node.Output = result.Output;

                    LogTaskComplete(_logger, node.Id, node.TokensUsed);
                    await EmitAsync(new SwarmEvent.TaskCompleted(plan.Id, node.Id, agentName, node.Description, result.Output, node.TokensUsed), onEvent, swarmContext, ct, config, plan.Id).ConfigureAwait(false);
                    return;
                }

                // Agent returned failure
                attempt++;
                node.RetryCount = attempt;
                LogTaskFailed(_logger, node.Id, attempt, result.Error ?? "Unknown error");

                if (attempt > config.MaxRetries)
                {
                    node.Status = SwarmTaskStatus.Failed;
                    node.Error = result.Error ?? "Agent returned failure.";
                    await EmitAsync(new SwarmEvent.TaskFailed(plan.Id, node.Id, agentName, node.Description, node.Error, attempt), onEvent, swarmContext, ct, config, plan.Id).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Per-task timeout, not swarm cancellation
                attempt++;
                node.RetryCount = attempt;
                LogTaskFailed(_logger, node.Id, attempt, "Task timed out");

                if (attempt > config.MaxRetries)
                {
                    node.Status = SwarmTaskStatus.Failed;
                    node.Error = $"Task timed out after {config.TaskTimeoutSeconds} seconds.";
                    await EmitAsync(new SwarmEvent.TaskFailed(plan.Id, node.Id, agentName, node.Description, node.Error, attempt), onEvent, swarmContext, ct, config, plan.Id).ConfigureAwait(false);
                }
            }
        }
    }

    private SovrantAgent CreateAgent(SwarmTaskNode node, SwarmPlan plan, SwarmConfig config)
    {
        // Each swarm task gets its own file-lock-aware executor so concurrent agents
        // cannot write to the same file. Auto-acquires locks for undeclared writes.
        // When permissions are set to "yolo" or "accept-edits", bypass confirmation prompts.
        var bypass = config.Permissions.Equals("yolo", StringComparison.OrdinalIgnoreCase)
                  || config.Permissions.Equals("accept-edits", StringComparison.OrdinalIgnoreCase);
        var innerExecutor = _factory.GetDefaultExecutor();

        // MCPs are opt-in at the orchestration level. When AllowedMcpServers is non-empty,
        // build a filtered registry that blocks MCP tools from unlisted servers while
        // preserving all native (non-MCP) tools. When the list is empty, MCP tools are
        // excluded entirely — agents get only the built-in tool set.
        var effectiveRegistry = BuildMcpFilteredRegistry(config);

        var swarmExecutor = new SwarmToolExecutor(
            innerExecutor, _fileLockManager, LockOwner(plan, node), bypass, bypass ? effectiveRegistry : null,
            fileLocksEnabled: config.FileLocksEnabled);

        // Priority 1: the team member picked for this task, or one the plan's team has under that name.
        var member = node.MemberId is not null ? _teamRegistry.GetMember(node.MemberId) : null;
        if (member is null && plan.TeamId is not null)
        {
            var agentName = ResolveAgentName(node, config);
            member = _teamRegistry.GetTeamMembers(plan.TeamId)
                .FirstOrDefault(m => m.Name.Equals(agentName, StringComparison.OrdinalIgnoreCase));
        }
        if (member is not null)
            return _factory.Create(member, swarmExecutor, effectiveRegistry);

        // Priority 2: Resolve from agent templates (built-in or user-defined)
        var templateName = node.AgentTemplate;
        if (templateName is not null && config.TemplateOverrides.TryGetValue(templateName, out var overridden))
            templateName = overridden;

        templateName ??= "coder";

        var template = _templates.TryGet(templateName);
        if (template is not null)
            return _factory.Create(template, executorOverride: swarmExecutor, toolsOverride: effectiveRegistry);

        // Priority 3: Fallback to raw parameters
        return _factory.Create(
            name: $"swarm-worker-{node.Id}",
            role: AgentRole.Coder,
            allowedTools: node.AllowedTools?.ToList(),
            executorOverride: swarmExecutor,
            toolsOverride: effectiveRegistry);
    }

    /// <summary>
    /// Returns an <see cref="IToolRegistry"/> that strips MCP tools from servers that are
    /// not listed in <see cref="SwarmConfig.AllowedMcpServers"/>.
    /// Non-MCP tools are always passed through.
    /// When <paramref name="config"/> lists no allowed servers, all MCP tools are excluded.
    /// </summary>
    private IToolRegistry BuildMcpFilteredRegistry(SwarmConfig config)
    {
        if (_mcpRegistry is null)
            return _toolRegistry; // No MCP registry available — nothing to filter.

        var toolToServer = _mcpRegistry.ToolToServer;
        if (toolToServer.Count == 0)
            return _toolRegistry; // No MCP tools registered at all.

        // Started from a chat, the servers the person switched on there count too.
        var allowedServers = new HashSet<string>(
            config.AllowedMcpServers.Concat(SessionContext.Current?.AllowedMcpServers ?? []),
            StringComparer.OrdinalIgnoreCase);

        // Build the permitted set: all non-MCP tool names plus MCP tools from allowed servers.
        var allDefinitions = _toolRegistry.GetDefinitions();
        var permitted = allDefinitions
            .Where(d => !toolToServer.ContainsKey(d.Name) || allowedServers.Contains(toolToServer[d.Name]))
            .Select(d => d.Name)
            .ToHashSet(StringComparer.Ordinal);

        return new FilteredToolRegistry(_toolRegistry, permitted);
    }

    /// <summary>Task ids repeat between swarms ("task-01"), and the locks are shared by all of them.</summary>
    private static string LockOwner(SwarmPlan plan, SwarmTaskNode node) => $"{plan.Id}/{node.Id}";

    /// <summary>
    /// A file named without a folder goes in the output directory, where the agent is told to write it. It is locked under
    /// the name as given too, because a task can also mean an existing file.
    /// </summary>
    private static IEnumerable<string> LockPaths(string file, string artifactsDir) =>
        Path.IsPathRooted(file) ? [file] : [file, Path.Combine(artifactsDir, file)];

    private static string BuildTaskPrompt(SwarmTaskNode node, SwarmPlan plan, string artifactsDir)
    {
        var sb = new StringBuilder();
        sb.Append("## Task: ").AppendLine(node.Description);
        sb.AppendLine();

        // Tell the agent where to write output files
        sb.Append("### Output directory: ").AppendLine(artifactsDir);
        sb.AppendLine("All files you create or modify should be placed in this directory unless the task explicitly references an existing file elsewhere.");
        sb.AppendLine();

        // Include predecessor outputs as context
        if (node.Dependencies.Count > 0)
        {
            sb.AppendLine("### Context from prerequisite tasks:");
            foreach (var depId in node.Dependencies)
            {
                var dep = plan.Tasks.FirstOrDefault(t => t.Id == depId);
                if (dep?.Output is not null)
                {
                    sb.Append("**").Append(depId).Append("** (").Append(dep.Description).AppendLine("):");
                    sb.AppendLine(dep.Output);
                    sb.AppendLine();
                }
            }
        }

        if (node.FilesToModify.Count > 0)
        {
            sb.Append("### Files to modify: ").AppendLine(string.Join(", ", node.FilesToModify));
        }

        if (plan.ReviewFeedback is { Length: > 0 } feedback)
        {
            sb.AppendLine();
            sb.AppendLine("### A reviewer found the previous attempt not good enough. Fix this:");
            sb.AppendLine(feedback);
        }

        sb.AppendLine();
        sb.Append("Original goal: ").AppendLine(plan.OriginalPrompt);

        return sb.ToString();
    }

    private static string ResolveAgentName(SwarmTaskNode node, SwarmConfig config)
    {
        var name = node.AgentTemplate;
        if (name is not null && config.TemplateOverrides.TryGetValue(name, out var overridden))
            return overridden;
        return name ?? "coder";
    }

    private static bool HasFailedDependency(SwarmTaskNode node, IList<SwarmTaskNode> allTasks)
    {
        return node.Dependencies.Any(depId =>
        {
            var dep = allTasks.FirstOrDefault(t => t.Id == depId);
            return dep is not null && dep.Status != SwarmTaskStatus.Completed;
        });
    }

    private static void CancelRemainingTasks(IList<SwarmTaskNode> tasks, int fromWave)
    {
        foreach (var task in tasks)
        {
            if (task.Wave >= fromWave && task.Status == SwarmTaskStatus.Pending)
            {
                task.Status = SwarmTaskStatus.Cancelled;
                task.Error = "Cancelled — token budget exceeded.";
            }
        }
    }

    private static string BuildCombinedOutput(IList<SwarmTaskNode> tasks)
    {
        var sb = new StringBuilder();
        foreach (var task in tasks.Where(t => t.Status == SwarmTaskStatus.Completed && t.Output is not null))
        {
            sb.Append("## ").Append(task.Id).Append(": ").AppendLine(task.Description);
            sb.AppendLine(task.Output);
            sb.AppendLine();
        }
        foreach (var task in tasks.Where(t => t.Status != SwarmTaskStatus.Completed))
        {
            sb.Append("## ").Append(task.Id).Append(": ").AppendLine(task.Description);
            sb.Append("Not done: ").AppendLine(task.Error ?? "it never ran.");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private async Task EmitAsync(
        SwarmEvent evt,
        Action<SwarmEvent>? onEvent,
        SwarmExecutionContext swarmContext,
        CancellationToken ct,
        SwarmConfig? config = null,
        string? swarmId = null)
    {
        onEvent?.Invoke(evt);
        await _session.RecordAsync(evt, swarmContext, ct).ConfigureAwait(false);

        if (_busClient is not null && config?.Federation is { Mode: not SwarmFederationMode.Silo } fed)
        {
            var ocConfig = fed.OpenClaw ?? new OpenClawConfig();
            var route = RouteResolver.Resolve(
                swarmId ?? string.Empty,
                swarmContext,
                fed.Mode,
                ocConfig.RoutePrefix,
                fed.ParentSwarmId);

            if (route is not null)
            {
                var payload = JsonSerializer.Serialize(evt, evt.GetType());
                await _busClient.PublishAsync(ocConfig.ServerName, route, payload, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Thread-safe token counter for concurrent task execution.</summary>
    internal sealed class TokenCounter
    {
        private readonly Lock _lock = new();
        private int _reported, _input, _output;
        private decimal? _cost;

        /// <summary>The estimate the budget is checked against.</summary>
        public int Value { get; private set; }

        public void Add(AgentResult result, int estimate)
        {
            lock (_lock)
            {
                Value += estimate;
                _input += result.InputTokens;
                _output += result.OutputTokens;
                _reported += result.InputTokens + result.OutputTokens is > 0 and var reported ? reported : estimate;
                if (result.CostUsd is { } cost) _cost = (_cost ?? 0) + cost;
            }
        }

        public void CopyTo(SwarmResult result)
        {
            lock (_lock)
                (result.TotalTokensUsed, result.InputTokens, result.OutputTokens, result.CostUsd) = (_reported, _input, _output, _cost);
        }
    }
}
