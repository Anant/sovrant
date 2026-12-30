using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Runtime.Tools;

/// <summary>Executes tools after evaluating them against the active permission policy and governance rules.</summary>
public sealed partial class DefaultToolExecutor : IToolExecutor, IToolGuard, IViewToolExecutor
{
    private readonly IToolRegistry _registry;
    private readonly IPermissionPolicy _policy;
    private readonly IGovernanceMonitor _governance;
    private readonly IToolConfirmationHandler _confirmationHandler;
    private readonly IPerTurnApprovalCache? _approvalCache;
    private readonly IMcpTrustGate? _trustGate;
    private readonly McpClientRegistry? _mcpRegistry;
    private readonly IAuditStore? _auditStore;
    private readonly IHostToolPolicy? _hostToolPolicy;
    private readonly FolderGate? _folderGate;
    private readonly CommandApprovalGate? _commandGate;
    private readonly ILogger<DefaultToolExecutor> _logger;

    [LoggerMessage(Level = LogLevel.Debug, Message = "Executing tool '{ToolName}'")]
    private static partial void LogExecuting(ILogger logger, string toolName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tool '{ToolName}' denied by permission policy")]
    private static partial void LogDenied(ILogger logger, string toolName);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Tool '{ToolName}' requires user confirmation")]
    private static partial void LogConfirmationRequired(ILogger logger, string toolName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Tool '{ToolName}' runs a command that was allowed before")]
    private static partial void LogRememberedApproval(ILogger logger, string toolName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tool '{ToolName}' not found in registry")]
    private static partial void LogNotFound(ILogger logger, string toolName);

    [LoggerMessage(Level = LogLevel.Error, Message = "Tool '{ToolName}' threw an exception")]
    private static partial void LogToolException(ILogger logger, string toolName, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Tool '{ToolName}' completed in {DurationMs}ms (is_error={IsError})")]
    private static partial void LogExecutionComplete(ILogger logger, string toolName, long durationMs, bool isError);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tool '{ToolName}' blocked by governance: {Reason}")]
    private static partial void LogGovernanceBlocked(ILogger logger, string toolName, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tool '{ToolName}' blocked by MCP trust gate (pattern='{Pattern}'): {Reason}")]
    private static partial void LogTrustBlocked(ILogger logger, string toolName, string pattern, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Tool '{ToolName}' requires MCP trust confirmation (pattern='{Pattern}')")]
    private static partial void LogTrustConfirmation(ILogger logger, string toolName, string pattern);

    public DefaultToolExecutor(
        IToolRegistry registry,
        IPermissionPolicy policy,
        IGovernanceMonitor governance,
        IToolConfirmationHandler confirmationHandler,
        ILogger<DefaultToolExecutor> logger,
        IPerTurnApprovalCache? approvalCache = null,
        IMcpTrustGate? trustGate = null,
        McpClientRegistry? mcpRegistry = null,
        IAuditStore? auditStore = null,
        IHostToolPolicy? hostToolPolicy = null)
        : this(registry, policy, governance, confirmationHandler, logger, approvalCache, trustGate, mcpRegistry, auditStore, hostToolPolicy, folderGate: null)
    {
    }

    internal DefaultToolExecutor(
        IToolRegistry registry,
        IPermissionPolicy policy,
        IGovernanceMonitor governance,
        IToolConfirmationHandler confirmationHandler,
        ILogger<DefaultToolExecutor> logger,
        IPerTurnApprovalCache? approvalCache,
        IMcpTrustGate? trustGate,
        McpClientRegistry? mcpRegistry,
        IAuditStore? auditStore,
        IHostToolPolicy? hostToolPolicy,
        FolderGate? folderGate,
        CommandApprovalGate? commandGate = null)
    {
        _folderGate = folderGate;
        _commandGate = commandGate;
        _registry = registry;
        _policy = policy;
        _governance = governance;
        _confirmationHandler = confirmationHandler;
        _approvalCache = approvalCache;
        _trustGate = trustGate;
        _mcpRegistry = mcpRegistry;
        _auditStore = auditStore;
        _hostToolPolicy = hostToolPolicy;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<ToolGuardResult> CheckAsync(string toolName, JsonElement input, CancellationToken ct = default)
    {
        input = InWorkingFolder(toolName, input);
        if (GetHostBlock(toolName) is { } hostBlock)
            return new(hostBlock, MustAsk: false);

        var (verdict, block) = await EvaluateGovernanceAsync(toolName, input, ct).ConfigureAwait(false);
        if (block is not null || _folderGate is null)
            return new(block, MustAsk: verdict.Action == GovernanceAction.Ask);

        var folders = await _folderGate.CheckAsync(toolName, input, mayAsk: false, ct).ConfigureAwait(false);
        if (folders.Refusal is { } refusal)
            return new(new ToolExecutionResult(false, refusal, IsError: true), MustAsk: false);
        return new(null, MustAsk: folders.MustAsk || verdict.Action == GovernanceAction.Ask, folders.Scope);
    }

    private ToolExecutionResult? GetHostBlock(string toolName)
    {
        if (_hostToolPolicy?.GetBlockReason(toolName) is not { } reason)
            return null;
        LogDenied(_logger, toolName);
        return new ToolExecutionResult(false, reason, IsError: true);
    }

    private async Task<(GovernanceVerdict Verdict, ToolExecutionResult? Block)> EvaluateGovernanceAsync(
        string toolName, JsonElement input, CancellationToken ct)
    {
        var filePath = input.ValueKind != JsonValueKind.Undefined &&
                       input.TryGetProperty("file_path", out var fp) ? fp.GetString() :
                       input.ValueKind != JsonValueKind.Undefined &&
                       input.TryGetProperty("path", out var p) ? p.GetString() : null;

        var context = new GovernanceContext(GovernancePhase.Pre, toolName, GetInputText(input), FilePath: filePath);
        var verdict = await _governance.EvaluateAsync(context, ct).ConfigureAwait(false);
        if (verdict.Action != GovernanceAction.Block)
            return (verdict, null);

        LogGovernanceBlocked(_logger, toolName, verdict.Reason);
        return (verdict, new ToolExecutionResult(false,
            $"Blocked by governance ({verdict.Rule}): {verdict.Reason}", IsError: true));
    }

    private async Task<ToolExecutionResult> RefuseFolderAsync(string toolName, JsonElement input, string reason, CancellationToken ct)
    {
        const string Rule = "directory_access_denied";
        LogGovernanceBlocked(_logger, toolName, reason);
        if (_auditStore is not null)
        {
            await _auditStore.LogGovernanceEventAsync(
                new GovernanceContext(GovernancePhase.Pre, toolName, GetInputText(input)),
                new GovernanceVerdict(GovernanceAction.Block, reason, Rule), ct).ConfigureAwait(false);
        }

        return new ToolExecutionResult(false, $"Blocked ({Rule}): {reason}", IsError: true);
    }

    private async Task<CommandApproval?> CheckCommandAsync(string toolName, JsonElement input, GovernanceVerdict verdict, CancellationToken ct) =>
        _commandGate is null ? null
            : await _commandGate.CheckAsync(toolName, input, asksEachTime: verdict.Action == GovernanceAction.Ask, ct).ConfigureAwait(false);

    private async Task<ConfirmationDecision> AskAsync(string toolName, JsonElement input, CommandApproval? command, CancellationToken ct)
    {
        ConfirmationDecision decision;
        // Waiting for the person doesn't use up the reply's own timeout (Phase 145 A8.1).
        using (Sovrant.Runtime.Conversation.RunDeadline.Current?.PauseForApproval())
        {
            decision = command is null
                ? await _confirmationHandler.RequestConfirmationAsync(toolName, input, ct).ConfigureAwait(false)
                : await _confirmationHandler.RequestCommandAsync(toolName, input, command.Options, ct).ConfigureAwait(false);
        }

        if (command is not null && _commandGate is not null)
            await _commandGate.RememberAsync(command, decision, ct).ConfigureAwait(false);
        return decision;
    }

    private static string? GetInputText(JsonElement input) =>
        input.ValueKind == JsonValueKind.Undefined ? null : input.ToString();

    private static JsonElement InWorkingFolder(string toolName, JsonElement input) =>
        WorkingFolder.Current is { } working ? ToolPaths.Anchor(toolName, input, working.Path) : input;

    /// <inheritdoc/>
    public Task<ToolExecutionResult> ExecuteAsync(
        string toolName,
        JsonElement input,
        CancellationToken ct = default) => RunAsync(toolName, input, view: null, ct);

    /// <inheritdoc/>
    public Task<ToolExecutionResult> ExecuteForViewAsync(ViewToolCall call, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        return RunAsync(call.ToolName, call.Input, call, ct);
    }

    // One path for the model's calls and a view's, so neither can skip a check the other has.
    private async Task<ToolExecutionResult> RunAsync(string toolName, JsonElement input, ViewToolCall? view, CancellationToken ct)
    {
        // Host policy first (shared Web servers): refused outright, before any approval prompt.
        if (GetHostBlock(toolName) is { } hostBlock)
            return hostBlock;

        // Before any check, so that what is approved is what runs.
        if (view is null)
            input = InWorkingFolder(toolName, input);

        // What a view asks for is treated as a change: Sovrant can't know what the integration's tool does.
        var isDestructive = view is not null || ModeAwarePermissionPolicy.IsDestructive(toolName);
        var decision = _policy.Evaluate(toolName, isDestructive);
        var approvedThisCall = false;

        if (decision == PolicyDecision.Deny)
        {
            LogDenied(_logger, toolName);
            return new ToolExecutionResult(false,
                $"Tool '{toolName}' is blocked in the current permission mode."
                + (_policy is IPermissionModeAccessor { Mode: PermissionMode.Plan }
                    ? " This is Plan mode: read what you need, then call ExitPlanMode with your steps so the person can approve them."
                    : string.Empty), IsError: true);
        }

        // Governance comes before the approval prompt, so nobody is asked to approve a command that would
        // then be blocked anyway.
        var (preVerdict, governanceBlock) = await EvaluateGovernanceAsync(toolName, input, ct).ConfigureAwait(false);
        if (governanceBlock is not null)
            return governanceBlock;
        // A skill's script asks every time, whatever the permission mode or a remembered answer says (Phase 169).
        if (string.Equals(toolName, "SkillScript", StringComparison.OrdinalIgnoreCase))
            preVerdict = new GovernanceVerdict(GovernanceAction.Ask, "A skill's script asks before every run.", "skill_script");

        // Then the conversation's own folders. The person may allow one, or choose where a new file goes.
        FolderGateResult? folders = null;
        if (_folderGate is not null && view is null)
        {
            folders = await _folderGate.CheckAsync(toolName, input, mayAsk: true, ct).ConfigureAwait(false);
            if (folders.Refusal is { } refusal)
                return await RefuseFolderAsync(toolName, input, refusal, ct).ConfigureAwait(false);
            approvedThisCall = folders.Approved;
            if (folders.SavedAs is not null)
            {
                input = folders.Input;
                (preVerdict, governanceBlock) = await EvaluateGovernanceAsync(toolName, input, ct).ConfigureAwait(false);
                if (governanceBlock is not null)
                    return governanceBlock;
            }
        }

        // A view's request is always put to the person: no permission mode or remembered answer covers it.
        if (view is not null)
        {
            LogConfirmationRequired(_logger, toolName);
            if (!await view.Approve(ct).ConfigureAwait(false))
            {
                LogDenied(_logger, toolName);
                return new ToolExecutionResult(false, $"Tool '{toolName}' was denied by the user.", IsError: true);
            }
            approvedThisCall = true;
        }

        switch (view is null ? decision : PolicyDecision.Allow)
        {
            case PolicyDecision.RequireConfirmation when !approvedThisCall:
                var command = await CheckCommandAsync(toolName, input, preVerdict, ct).ConfigureAwait(false);
                if (command?.IsAllowed == true)
                {
                    LogRememberedApproval(_logger, toolName);
                    break;
                }
                // Already said "always allow this turn" for this tool, unless the command is one to ask about every time.
                if (_approvalCache is not null && _approvalCache.IsAllowed(toolName) && command?.Options.CannotRemember is null)
                    break;
                LogConfirmationRequired(_logger, toolName);
                var userDecision = await AskAsync(toolName, input, command, ct).ConfigureAwait(false);
                if (userDecision == ConfirmationDecision.Deny)
                {
                    LogDenied(_logger, toolName);
                    return new ToolExecutionResult(false,
                        $"Tool '{toolName}' was denied by the user.", IsError: true);
                }
                if (userDecision == ConfirmationDecision.AllowForTurn)
                    _approvalCache?.Allow(toolName);
                approvedThisCall = true;
                break;
        }

        var handler = view?.Handler;
        if (view is null && !_registry.TryGetHandler(toolName, out handler) || handler is null)
        {
            LogNotFound(_logger, toolName);
            return new ToolExecutionResult(false,
                $"Unknown tool: '{toolName}'.", IsError: true);
        }

        // MCP trust gate — only fires for tools that belong to a connected MCP server.
        var mcpServerName = view?.Server;
        if (_trustGate is not null &&
            (mcpServerName is not null || _mcpRegistry?.ToolToServer.TryGetValue(toolName, out mcpServerName) == true))
        {
            var trustVerdict = await _trustGate.EvaluateAsync(toolName, mcpServerName, ct).ConfigureAwait(false);

            if (_auditStore is not null && trustVerdict.Action != McpTrustAction.Allow)
            {
                _ = _auditStore.LogMcpTrustEventAsync(
                    toolName, mcpServerName, trustVerdict.Action.ToString(),
                    trustVerdict.MatchedPattern, trustVerdict.Reason, sessionId: null, ct)
                    .ContinueWith(static t => { }, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            }

            if (trustVerdict.Action == McpTrustAction.Block)
            {
                LogTrustBlocked(_logger, toolName, trustVerdict.MatchedPattern ?? "*", trustVerdict.Reason ?? string.Empty);
                return new ToolExecutionResult(false,
                    $"Blocked by MCP trust policy (pattern '{trustVerdict.MatchedPattern}'): {trustVerdict.Reason}",
                    IsError: true);
            }

            if (trustVerdict.Action == McpTrustAction.RequireConfirmation &&
                view is null && _approvalCache?.IsAllowed(toolName) != true)
            {
                LogTrustConfirmation(_logger, toolName, trustVerdict.MatchedPattern ?? "*");
                var trustDecision = await AskAsync(toolName, input, command: null, ct).ConfigureAwait(false);
                if (trustDecision == ConfirmationDecision.Deny)
                {
                    LogDenied(_logger, toolName);
                    return new ToolExecutionResult(false,
                        $"Tool '{toolName}' was denied by the user.", IsError: true);
                }
                if (trustDecision == ConfirmationDecision.AllowForTurn)
                    _approvalCache?.Allow(toolName);
                approvedThisCall = true;
            }
        }

        // "Ask each time": an earlier approval or a relaxed permission mode doesn't cover this call.
        if (preVerdict.Action == GovernanceAction.Ask && !approvedThisCall)
        {
            LogConfirmationRequired(_logger, toolName);
            var command = await CheckCommandAsync(toolName, input, preVerdict, ct).ConfigureAwait(false);
            var ruleDecision = await AskAsync(toolName, input, command, ct).ConfigureAwait(false);
            if (ruleDecision == ConfirmationDecision.Deny)
            {
                LogDenied(_logger, toolName);
                return new ToolExecutionResult(false,
                    $"Not approved ({preVerdict.Rule}): {preVerdict.Reason}", IsError: true);
            }
            if (ruleDecision == ConfirmationDecision.AllowForTurn)
                _approvalCache?.Allow(toolName);
        }

        LogExecuting(_logger, toolName);
        var sw = Stopwatch.StartNew();
        try
        {
            string output;
            using (FolderScope.Begin(folders?.Scope))
                output = await handler(input, ct).ConfigureAwait(false);
            if (ToolPaths.WrittenFile(toolName, input) is { } written && !output.StartsWith("Error", StringComparison.Ordinal))
                WorkingFolder.Current?.NoteWrite(written);
            if (folders?.SavedAs is { } savedAs)
                output = $"[The person chose where to save this file: {savedAs}]\n{output}";

            // Post-execution governance check
            var postContext = new GovernanceContext(GovernancePhase.Post, toolName, GetInputText(input), output);
            var postVerdict = await _governance.EvaluateAsync(postContext, ct).ConfigureAwait(false);
            if (postVerdict.Action == GovernanceAction.Warn)
                output = $"[Governance warning — {postVerdict.Rule}: {postVerdict.Reason}]\n{output}";

            // Large results (> 50 KB) are offloaded to a temp file.
            if (output.Length > 50 * 1024 && view is null)
                output = await OffloadToTempFileAsync(toolName, output, ct).ConfigureAwait(false);

            // Pre-execution warning appended after output
            if (preVerdict.Action == GovernanceAction.Warn)
                output = $"[Governance warning — {preVerdict.Rule}: {preVerdict.Reason}]\n{output}";

            sw.Stop();
            LogExecutionComplete(_logger, toolName, sw.ElapsedMilliseconds, false);
            return new ToolExecutionResult(true, output);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException ex)
        {
            sw.Stop();
            LogToolException(_logger, toolName, ex);
            LogExecutionComplete(_logger, toolName, sw.ElapsedMilliseconds, true);
            return new ToolExecutionResult(false, ex.Message, IsError: true);
        }
        catch (IOException ex)
        {
            sw.Stop();
            LogToolException(_logger, toolName, ex);
            LogExecutionComplete(_logger, toolName, sw.ElapsedMilliseconds, true);
            return new ToolExecutionResult(false, ex.Message, IsError: true);
        }
        catch (InvalidDataException ex)
        {
            sw.Stop();
            LogToolException(_logger, toolName, ex);
            LogExecutionComplete(_logger, toolName, sw.ElapsedMilliseconds, true);
            return new ToolExecutionResult(false, ex.Message, IsError: true);
        }
        catch (UnauthorizedAccessException ex)
        {
            sw.Stop();
            LogToolException(_logger, toolName, ex);
            LogExecutionComplete(_logger, toolName, sw.ElapsedMilliseconds, true);
            return new ToolExecutionResult(false, $"Access denied: {ex.Message}", IsError: true);
        }
        catch (DbException ex)
        {
            // Infrastructure failure — not something the LLM can retry its way out of.
            // The INTERNAL_ERROR prefix lets the turn loop detect and abort after one repeat.
            sw.Stop();
            LogToolException(_logger, toolName, ex);
            LogExecutionComplete(_logger, toolName, sw.ElapsedMilliseconds, true);
            return new ToolExecutionResult(false,
                $"[INTERNAL_ERROR] {ex.GetType().Name}: {ex.Message}. " +
                "This is an internal system error; do not retry this tool with the same inputs. " +
                "Report the failure to the user.",
                IsError: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            // Catch-all so that unexpected tool failures (Win32Exception, etc.)
            // never crash the REPL — they are returned as error results to the LLM.
            sw.Stop();
            LogToolException(_logger, toolName, ex);
            LogExecutionComplete(_logger, toolName, sw.ElapsedMilliseconds, true);
            return new ToolExecutionResult(false, $"{ex.GetType().Name}: {ex.Message}", IsError: true);
        }
    }

    private const string OffloadPrefix = "sovrant_";

    /// <summary>
    /// Whether <paramref name="path"/> is a large result this class saved, which the agent has to be able to read
    /// back whatever the folder limit says.
    /// </summary>
    internal static bool IsOffloadedOutput(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        return name.StartsWith(OffloadPrefix, StringComparison.Ordinal)
            && name.Length > 32 && Guid.TryParseExact(name[^32..], "N", out _)
            && path == Path.Combine(Path.GetTempPath(), Path.GetFileName(path))
            && File.Exists(path) && new FileInfo(path).LinkTarget is null;
    }

    private static async Task<string> OffloadToTempFileAsync(
        string toolName,
        string content,
        CancellationToken ct)
    {
        // Sanitize tool name to prevent path traversal in temp file names.
        var safeName = SanitizeToolName(toolName);
        var tempPath = Path.Combine(Path.GetTempPath(), $"{OffloadPrefix}{safeName}_{Guid.NewGuid():N}.txt");
        // Only this user may read it: a command's output can hold anything.
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var writer = new StreamWriter(tempPath, new System.Text.UTF8Encoding(false), options);
        await using (writer.ConfigureAwait(false))
            await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);
        return $"[Large output ({content.Length:N0} bytes) written to: {tempPath}]";
    }

    private static string SanitizeToolName(string name)
    {
        // Replace any character that isn't alphanumeric, hyphen, or underscore.
        var span = name.AsSpan();
        Span<char> buffer = stackalloc char[Math.Min(span.Length, 64)];
        var len = 0;
        for (var i = 0; i < span.Length && len < buffer.Length; i++)
        {
            var c = span[i];
            buffer[len++] = char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_';
        }
        return new string(buffer[..len]);
    }
}
