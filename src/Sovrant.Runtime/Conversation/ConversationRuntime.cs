using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sovrant.Api.Routing;
using Sovrant.Api.Types;
using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Hooks;
using Sovrant.Runtime.Memory;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Storage;
using Sovrant.Api.Capabilities;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Metrics;
using Sovrant.Runtime.Tools;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Conversation;

/// <summary>
/// Drives an agentic loop: sends messages to the LLM, handles tool use, persists the session,
/// and streams <see cref="RuntimeEvent"/>s to the caller.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "_turnGate only holds a handle once AvailableWaitHandle is used, which it never is.")]
public sealed partial class ConversationRuntime : IConversationRuntime
{
    private const int MaxToolRounds = 20;
    private readonly IWorkspaceSettingsStore? _settings;
    private const int MaxRepeatedToolCalls = 3;

    private readonly ISmartRouter _router;
    private readonly IToolExecutor _toolExecutor;
    private readonly IToolRegistry _toolRegistry;
    private readonly ISessionStore _sessionStore;
    private readonly SovrantConfig _config;

    /// <summary>
    /// The model for this turn: the conversation's own choice (<see cref="SessionContext"/>, set per
    /// session by the host — Phase 145: each member's pick on a shared Web server; Server's per-session
    /// model) or else the install default. Never read the global <c>_config.Model</c> directly.
    /// </summary>
    private string Model => AgentModel is { Length: > 0 } own ? own
        : SessionContext.Current?.Model is { Length: > 0 } m ? m : _config.Model;

    /// <summary>Shown when a turn starts and no model has been chosen.</summary>
    internal const string NoModelReason =
        "No model is set. Pick one in the model menu. On the command line, use --model or set SOVRANT_MODEL.";

    /// <summary>The model an agent was given; it wins over the model of the conversation that started the agent.</summary>
    internal string? AgentModel { get; init; }

    /// <summary>Offer tools whatever the message says: set for agents, whose message is always work to do.</summary>
    internal bool AlwaysOfferTools { get; init; }

    /// <summary>Who the work is for. An agent started from a chat has no owner of its own and works for that chat's.</summary>
    private string? OwnerUserId => _ownerUserId ?? SessionContext.Current?.OwnerUserId;
    private readonly ILogger<ConversationRuntime> _logger;
    private readonly IHookRunner _hookRunner;
    private readonly MemoryInjector? _memoryInjector;
    private readonly Workspaces.IWorkspaceService? _workspaceService;
    private readonly Projects.IProjectService? _projectService;
    private readonly IModelCapabilityRegistry? _capabilityRegistry;
    private readonly Governance.IIntentGate? _intentGate;
    private readonly Metrics.CostModelLoggerFacade? _costFacade;
    private readonly ITokenUsageStore? _usageStore;
    private readonly ILiveSettings<CompactionSettings> _compaction;
    private readonly Permissions.IPerTurnApprovalCache? _approvalCache;
    private readonly McpClientRegistry? _mcpClients;
    private readonly IArtifactStore? _artifactStore;
    private readonly TrustBoundary.IPromptSanitizer? _sanitizer;
    private readonly Prompt.IKnowledgeRouter? _knowledgeRouter;
    private readonly Knowledge.IKnowledgeAttributionStore? _attributionStore;
    private readonly List<InputMessage> _history = [];

    // Phase 148: items kept word for word across compactions (restored from the saved summary).
    private CompactionPins _compactionPins = CompactionPins.None;
    private string _systemPrompt;
    private readonly Folders.IFolderService? _folders;
    private readonly ChatFiles.LocalChatFileStore? _chatFiles;
    /// <summary>Once true, all subsequent turns expose tools (session used tools at least once).</summary>
    private bool _sessionHasUsedTools;
    /// <summary>1 once the MCP hint has been baked into _systemPrompt; 0 until then. Int for Interlocked.</summary>
    private int _mcpHintInjected;

    [LoggerMessage(Level = LogLevel.Information, Message = "Turn started: session={SessionId}, model={Model}")]
    private static partial void LogTurnStart(ILogger logger, string sessionId, string model);

    [LoggerMessage(Level = LogLevel.Information, Message = "Turn complete: duration_ms={DurationMs}, tokens_in={TokensIn}, tokens_out={TokensOut}")]
    private static partial void LogTurnComplete(ILogger logger, long durationMs, int tokensIn, int tokensOut);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Tool round {Round}/{Max} for session '{SessionId}'")]
    private static partial void LogToolRound(ILogger logger, int round, int max, string sessionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Maximum tool rounds ({Max}) reached for session '{SessionId}'")]
    private static partial void LogMaxRoundsReached(ILogger logger, int max, string sessionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not save what a turn used")]
    private static partial void LogUsageNotSaved(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to build MCP hint; continuing without it")]
    private static partial void LogMcpHintFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Knowledge routing failed; continuing without addendum")]
    private static partial void LogKnowledgeRoutingFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Tool call loop detected: '{ToolName}' called {Count} times consecutively for session '{SessionId}' — breaking loop")]
    private static partial void LogToolCallLoop(ILogger logger, string toolName, int count, string sessionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Aborting turn: tool '{ToolName}' failed with identical input twice in session {SessionId} — treating as deterministic failure")]
    private static partial void LogInternalErrorRepeat(ILogger logger, string toolName, string sessionId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Tool dispatched: tool={ToolName}")]
    private static partial void LogToolDispatched(ILogger logger, string toolName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Artifact scope override: caller '{UserId}' is not a member of requested workspace '{WorkspaceId}'; using their own workspace instead")]
    private static partial void LogScopeOverride(ILogger logger, string workspaceId, string userId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Artifact scope override: caller '{UserId}' can't open requested project '{ProjectId}'; using the default project instead")]
    private static partial void LogProjectOverride(ILogger logger, string projectId, string userId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Tool complete: tool={ToolName}, duration_ms={DurationMs}, is_error={IsError}")]
    private static partial void LogToolResult(ILogger logger, string toolName, long durationMs, bool isError);

    [LoggerMessage(Level = LogLevel.Information, Message = "Content discipline miss: assistant emitted a {Lines}-line code fence in chat (session={SessionId}); should have used Artifact.write")]
    private static partial void LogContentDisciplineMiss(ILogger logger, int lines, string sessionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Auto-save of fenced block failed for session {SessionId}")]
    private static partial void LogAutoSaveFailed(ILogger logger, Exception ex, string sessionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "LLM request failed: {Error}")]
    private static partial void LogRequestFailed(ILogger logger, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "LLM request failed (attempt {Attempt}/{Max}): {Error} — retrying in {DelayMs} ms")]
    private static partial void LogRetry(ILogger logger, int attempt, int max, string error, int delayMs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Context compacted for session '{SessionId}': {Kept} messages summarized at {Tokens} input tokens")]
    private static partial void LogCompacted(ILogger logger, string sessionId, int kept, int tokens);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to inject multi-layered memory into system prompt")]
    private static partial void LogMemoryInjectionFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Provider selected: provider={Provider}")]
    private static partial void LogProviderSelected(ILogger logger, string provider);

    private string _sessionId = Guid.NewGuid().ToString("N");
    private string? _ownerUserId;

    /// <inheritdoc/>
    public string SessionId => _sessionId;

    public ConversationRuntime(
        ISmartRouter router,
        IToolExecutor toolExecutor,
        IToolRegistry toolRegistry,
        ISessionStore sessionStore,
        SovrantConfig config,
        ILogger<ConversationRuntime> logger,
        IHookRunner? hookRunner = null,
        MemoryInjector? memoryInjector = null,
        string? systemPromptOverride = null,
        IModelCapabilityRegistry? capabilityRegistry = null,
        Governance.IIntentGate? intentGate = null,
        Metrics.CostModelLoggerFacade? costFacade = null,
        IWorkspaceSettingsStore? settings = null,
        ILiveSettings<CompactionSettings>? compaction = null,
        Permissions.IPerTurnApprovalCache? approvalCache = null,
        McpClientRegistry? mcpClients = null,
        Prompt.ICapabilityCatalog? capabilityCatalog = null,
        IArtifactStore? artifactStore = null,
        TrustBoundary.IPromptSanitizer? sanitizer = null,
        Prompt.IKnowledgeRouter? knowledgeRouter = null,
        Knowledge.IKnowledgeAttributionStore? attributionStore = null,
        Workspaces.IWorkspaceService? workspaceService = null,
        Folders.IFolderService? folders = null,
        Engines.IAgentEngineSelector? engines = null,
        Checks.ICheckPlanner? checkPlanner = null,
        ITokenUsageStore? usageStore = null,
        ChatFiles.LocalChatFileStore? chatFiles = null,
        Library.ILibraryService? library = null,
        Skills.ISkillService? skills = null,
        Projects.IProjectService? projects = null)
    {
        _projectService = projects;
        _chatFiles = chatFiles;
        _library = library;
        _skills = skills;
        _usageStore = usageStore;
        _engines = engines;
        _checkPlanner = checkPlanner;
        _folders = folders;
        _workspaceService = workspaceService;
        _router = router;
        _toolExecutor = toolExecutor;
        _toolRegistry = toolRegistry;
        _sessionStore = sessionStore;
        _config = config;
        _logger = logger;
        _hookRunner = hookRunner ?? NullHookRunner.Instance;
        _memoryInjector = memoryInjector;
        _capabilityRegistry = capabilityRegistry;
        _intentGate = intentGate;
        _costFacade = costFacade;
        // Hot-reload path: when DI supplies a live wrapper, use it directly so
        // Settings UI changes take effect on the next turn. Otherwise fall back
        // to a static snapshot resolved once from env > store > settings.json.
        _compaction = compaction ?? LiveSettings.Static(
            CompactionSettings.Resolve(settings, fallback: _config.CompactThreshold));
        _settings = settings;
        _approvalCache = approvalCache;
        _mcpClients = mcpClients;
        _artifactStore = artifactStore;
        _sanitizer = sanitizer;
        _knowledgeRouter = knowledgeRouter;
        _attributionStore = attributionStore;
        _systemPrompt = systemPromptOverride ?? BuildSystemPrompt(capabilityCatalog);
    }

    /// <inheritdoc/>
    public async Task InitializeSessionAsync(
        string? sessionId,
        string? ownerUserId = null,
        CancellationToken ct = default)
    {
        // Even for transient (null sessionId) runtimes we still want to stamp
        // the caller's user id on the auto-generated session row so Phase 38
        // ownership is enforced for stateless one-shot requests as well.
        _ownerUserId = ownerUserId;

        if (sessionId is null) return;

        _sessionId = sessionId;
        await LoadHistoryAsync(ct).ConfigureAwait(false);

        // Inject multi-layered memory (session summaries, learned patterns, instincts)
        // plus user-saved workspace_memory entries scoped to the active workspace/project (Phase 81).
        if (_memoryInjector is not null)
        {
            try
            {
                var project = Directory.GetCurrentDirectory();
                // Env var wins (CLI/agent case). In the web server context the env var is
                // typically unset, so we resolve the owner's personal workspace instead so
                // each user gets their own workspace memories rather than a shared global.
                var workspaceId = Environment.GetEnvironmentVariable("SOVRANT_WORKSPACE_ID");
                if (string.IsNullOrEmpty(workspaceId) && _workspaceService is not null && !string.IsNullOrEmpty(_ownerUserId))
                {
                    var ws = await _workspaceService.GetPersonalAsync(_ownerUserId, ct).ConfigureAwait(false);
                    workspaceId = ws?.WorkspaceId;
                }
                var projectId = Environment.GetEnvironmentVariable("SOVRANT_PROJECT_ID");
                var memorySection = await _memoryInjector
                    .BuildMemorySectionAsync(project, workspaceId, projectId, ownerUserId: _ownerUserId, ct)
                    .ConfigureAwait(false);
                if (!string.IsNullOrEmpty(memorySection))
                    _systemPrompt += memorySection;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Memory injection is best-effort — never block session initialization.
                LogMemoryInjectionFailed(_logger, ex);
            }
        }
    }

    /// <inheritdoc/>
    public async Task ReloadHistoryAsync(CancellationToken ct = default)
    {
        await _turnGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await LoadHistoryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _turnGate.Release();
        }
    }

    /// <summary>Replaces what the model is sent with the saved conversation: the version on screen.</summary>
    private async Task LoadHistoryAsync(CancellationToken ct)
    {
        _history.Clear();
        _compactionPins = CompactionPins.None;
        _sessionHasUsedTools = false;
        await ReadToolGroupsAsync(ct).ConfigureAwait(false);

        var entries = await _sessionStore.LoadAsync(_sessionId, _ownerUserId, ct).ConfigureAwait(false);
        foreach (var entry in entries)
        {
            switch (entry.Role)
            {
                case "user" when !string.IsNullOrEmpty(entry.Content):
                    // A user message followed by another one never got a reply (its turn failed):
                    // only answered messages go to the model.
                    DropUnansweredTail();
                    _history.Add(InputMessage.UserText(entry.Content));
                    break;
                case "assistant" when !string.IsNullOrEmpty(entry.Content):
                    _history.Add(InputMessage.AssistantText(entry.Content));
                    break;
                case "tool_result":
                    // This conversation works with tools, so its next message is offered them too.
                    _sessionHasUsedTools = true;
                    break;
                case ConversationCompaction.EntryRole when ConversationCompaction.Parse(entry.Content) is { } compaction:
                    // Phase 148: send the saved summary plus the messages it kept, not the full history.
                    var kept = _history.GetRange(Math.Max(0, _history.Count - compaction.Kept), Math.Min(compaction.Kept, _history.Count));
                    var rebuilt = ConversationCompaction.Rebuild(compaction.Summary, kept);
                    _history.Clear();
                    _history.AddRange(rebuilt);
                    _compactionPins = compaction.Pins ?? CompactionPins.None;
                    break;
            }
        }

        // The last message may be unanswered too (the previous turn failed).
        DropUnansweredTail();
    }

    /// <summary>Starts <paramref name="work"/> with the async-local state of <paramref name="flow"/>.</summary>
    private static Task<T> RunInFlow<T>(ExecutionContext? flow, Func<Task<T>> work)
    {
        if (flow is null)
            return work();
        Task<T>? started = null;
        ExecutionContext.Run(flow, _ => started = work(), null);
        return started!;
    }

    /// <summary>Held while a turn runs.</summary>
    private readonly SemaphoreSlim _turnGate = new(1, 1);

    /// <inheritdoc/>
    public async IAsyncEnumerable<RuntimeEvent> RunTurnAsync(
        string userMessage,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // A stopped turn may still be winding down when the next message arrives. They share the history, so one at a time.
        await _turnGate.WaitAsync(ct).ConfigureAwait(false);
        var usage = new TurnUsage();
        try
        {
            await foreach (var ev in RunTurnCoreAsync(userMessage, usage, ct).ConfigureAwait(false))
                yield return ev;

            if (await RecordUsageAsync(usage).ConfigureAwait(false) is { } cost)
                yield return cost;
        }
        finally
        {
            // However the turn ended (error, timeout, Stop), what it used is recorded and finished work is kept.
            try
            {
                _ = await RecordUsageAsync(usage).ConfigureAwait(false);
                if (!usage.Answered)
                    await KeepFinishedWorkAsync().ConfigureAwait(false);
            }
            finally
            {
                _turnGate.Release();
            }
        }
    }

    private async IAsyncEnumerable<RuntimeEvent> RunTurnCoreAsync(
        string userMessage,
        TurnUsage usage,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var turnSw = Stopwatch.StartNew();
        LogTurnStart(_logger, SessionId, Model);

        // Ambient logging scope — session_id and model appear on every log line within this turn.
        using var sessionScope = _logger.BeginScope(
            new Dictionary<string, object?> { ["session_id"] = SessionId, ["model"] = Model });

        // Phase 87 Track E — fresh "always allow this turn" approval set for
        // each turn. Disposed when the turn ends (including early returns).
        using var approvalScope = _approvalCache?.BeginTurn();

        // Before anything is saved or sent, so a message the engine can't take is not half-sent.
        if (await ChooseEngineAsync(ct).ConfigureAwait(false) is { } unavailable)
        {
            yield return new RuntimeEvent.EngineUnavailable(unavailable);
            yield break;
        }

        // A previous turn in this conversation that failed leaves its request at the end; drop it so
        // this message isn't read as a reminder to finish it.
        DropUnansweredTail();
        var firstTurn = _history.Count == 0;
        var requestMessage = InputMessage.UserText(userMessage);
        _history.Add(requestMessage);
        var messageId = await AppendSessionEntryAsync("user", userMessage, ct).ConfigureAwait(false);
        var (fileNote, attached) = await AttachFilesAsync(messageId, ct).ConfigureAwait(false);
        using var fileAccess = attached.Count > 0 ? ChatFiles.AttachedFiles.Begin(attached, _chatFiles!.Extractors) : null;
        ApplyToolGroupChoices();
        await SaveToolGroupsAsync(ct).ConfigureAwait(false);
        if (firstTurn && _engine is not null)
            await _engines!.KeepAsync(_sessionId, _engine.Id, _ownerUserId, ct).ConfigureAwait(false);

        // Phase 116 F — set ambient attribution scope for this turn so tools can record
        // provenance without needing a store reference. Turn index = completed turn pairs.
        var turnIndex = (_history.Count - 1) / 2;
        using var attributionScopeDisposable = _attributionStore is not null
            ? Knowledge.AttributionScope.Begin(_sessionId, turnIndex, _attributionStore)
            : null;

        // Phase 133 — lets tools that start runs (TeamRun, Swarm) record which
        // conversation launched them, for the sidebar's derived labels.
        using var turnContextScope = TurnContext.Begin(_sessionId, _ownerUserId);

        var turnTimeoutSeconds = int.TryParse(
            Environment.GetEnvironmentVariable("SOVRANT_TURN_TIMEOUT_SECONDS"), out var tts) && tts > 0 ? tts : 300;
        var originalCt = ct;
        using var turnCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Phase 145 A8.1: the per-reply timeout plus the admin's run time limit. Waiting for an approval
        // pauses the per-reply timeout (the person may be away) but still counts toward the run limit.
        using var deadline = RunDeadline.Begin(turnCts, TimeSpan.FromSeconds(turnTimeoutSeconds), RunLimits.Load(_settings));
        // A8.3: a security sign-out of the owner stops this reply.
        using var running = Auth.RunningWork.Track(
            SessionContext.Current?.OwnerUserId ?? _ownerUserId ?? Auth.AmbientPrincipal.Current?.UserId, turnCts);
        ct = turnCts.Token;
        // Read for every message: the person can change the folders between two of them.
        var chat = _folders is not null && HostToolsAvailable()
            ? await _folders.GetForChatAsync(SessionContext.Current?.OwnerUserId ?? _ownerUserId,
                SessionContext.Current?.SessionId ?? _sessionId, ct).ConfigureAwait(false)
            : null;
        var folderNote = (chat is null ? string.Empty : Folders.FolderNote.For(chat, _folders!.ServerManaged)) + fileNote;

        // Phase 165: the chat works in its folder. An agent it starts works in the same one.
        var outer = Folders.WorkingFolder.Current;
        var own = outer is null && UsesChatFolder && chat is not null && WorkingPath(chat) is { } path
            ? new Folders.WorkingFolder(path, SessionContext.Current?.SessionId ?? SessionId)
            : null;
        using var workingScope = own?.Begin();
        var working = own ?? outer;
        var instructions = working is not null && SessionContext.Current?.FollowFolderInstructions != false
            ? Folders.FolderInstructions.Read(working.Path)
            : null;
        // Checks are for chats: not for an agent on a task, which answers to whoever started it.
        var checks = own is not null && !AlwaysOfferTools && _checkPlanner is not null
            && SessionContext.Current?.CheckCodeChanges != false
            && _toolRegistry.GetDefinitions().Any(t => t.Name == "Bash");
        // Phase 169: what this reply reads from the Library. An agent started by a chat reads as that chat.
        var libraryChat = Library.LibraryReply.Current ?? await LibraryChatAsync(ct).ConfigureAwait(false);
        using var libraryScope = Library.LibraryReply.Begin(libraryChat);
        _replyLibraryChat = libraryChat;
        var libraryNote = await LibraryNoteAsync(libraryChat, ct).ConfigureAwait(false);
        libraryNote += await SkillNoteAsync(libraryChat, userMessage, ct).ConfigureAwait(false);
        var turnFlowWithFolder = ExecutionContext.Capture();

        var turn = new TurnState(userMessage, requestMessage, folderNote, usage, turnSw, turnFlowWithFolder, originalCt)
        {
            Deadline = deadline,
            MaxRounds = MaxToolRounds,
            Working = working,
            Instructions = instructions,
            WorkNote = HostToolsAvailable() ? WorkNote(working, instructions, checks) : string.Empty,
            LibraryNote = libraryNote,
            CheckChanges = checks,
            ForceChecks = checks && userMessage == Checks.CodeCheckRequests.CheckAgain,
            HasFiles = attached.Count > 0,
        };
        using var planMode = PlanModeForReply.Begin(SessionContext.Current);
        using var folderHold = _folders?.BeginReply(SessionContext.Current?.SessionId ?? _sessionId);
        var loop = _engine is null ? RunOwnLoopAsync(turn, ct) : RunOnEngineAsync(_engine, turn, ct);
        await foreach (var ev in loop.ConfigureAwait(false))
            yield return ev;

        // Every other ending has reported itself.
        if (turn.TimedOut && !running.StoppedBySignOut && !deadline.RunLimitReached)
            yield return new RuntimeEvent.ReplyLimitReached($"{deadline.TurnTimeout.TotalMinutes:0.#} minutes");
        if (turn.TimedOut)
            yield return new RuntimeEvent.RuntimeError(running.StoppedBySignOut ? Auth.RunningWork.StoppedMessage
                : deadline.RunLimitReached ? RunLimits.StoppedMessage(deadline.RunLimit)
                : $"Turn timed out after {deadline.TurnTimeout.TotalSeconds:0} seconds.");
    }

    /// <summary>Sovrant's own engine: ask the model, run the tools it calls, and again until it answers.</summary>
    private async IAsyncEnumerable<RuntimeEvent> RunOwnLoopAsync(TurnState turn, [EnumeratorCancellation] CancellationToken ct)
    {
        while (true)
        {
            await foreach (var ev in NextReplyAsync(turn, ct).ConfigureAwait(false))
                yield return ev;
            if (turn.Ended) yield break;

            foreach (var call in turn.ToolCalls)
            {
                await foreach (var ev in RunToolAsync(turn, call, ct).ConfigureAwait(false))
                    yield return ev;
                if (turn.Ended) yield break;
            }

            if (FinishRound(turn) is { } failure)
            {
                yield return new RuntimeEvent.RuntimeError(failure);
                yield break;
            }
        }
    }

    /// <summary>
    /// Asks the model for its next reply and passes it on. Afterwards <see cref="TurnState.ToolCalls"/> holds the tools it
    /// wants run, or <see cref="TurnState.Ended"/> is set because it answered or the turn can't go on.
    /// </summary>
    private async IAsyncEnumerable<RuntimeEvent> ModelReplyAsync(TurnState turn, [EnumeratorCancellation] CancellationToken ct)
    {
        turn.ToolCalls = [];
        turn.Results.Clear();
        if (ct.IsCancellationRequested && !turn.OriginalCt.IsCancellationRequested)
        {
            turn.TimedOut = turn.Ended = true;
            yield break;
        }
        if (turn.FinishNow is null && turn.Round >= turn.MaxRounds)
        {
            LogMaxRoundsReached(_logger, turn.MaxRounds, SessionId);
            turn.FinishNow = $"You have used all {turn.MaxRounds} rounds of tool calls for this message.";
            yield return new RuntimeEvent.ReplyLimitReached($"{turn.MaxRounds} rounds of actions");
        }

        using var turnScope = _logger.BeginScope(
            new Dictionary<string, object?> { ["turn"] = turn.Round });

        if (turn.Round > 0)
            LogToolRound(_logger, turn.Round, turn.MaxRounds, SessionId);

        var allTools = _toolRegistry.GetDefinitions();

        // Phase 116 G — on the first round, score MCP tools for this turn's intent
        // and build a per-turn allow-set. Subsequent tool rounds reuse the same filter.
        if (turn.Round == 0 && _knowledgeRouter is not null && _mcpClients is not null
            && _mcpClients.ToolToServer.Count > 0)
        {
            var mcpDefs = allTools
                .Where(t => _mcpClients.ToolToServer.ContainsKey(t.Name))
                .ToList();
            if (mcpDefs.Count > 0)
            {
                var selected = _knowledgeRouter.SelectMcpTools(turn.UserMessage, mcpDefs);
                // Only apply the filter if it actually reduces the MCP tool set.
                if (selected.Count < mcpDefs.Count)
                    turn.McpToolFilter = selected
                        .Select(t => t.Name)
                        .ToHashSet(StringComparer.Ordinal);
            }
        }

        // Phase 59a — On the first round, use the semantic intent gate (if
        // available) to decide whether tools should be exposed. Falls back
        // to the legacy keyword matcher when no gate is registered.
        // Once a session has used tools, always expose them on subsequent turns
        // so the LLM can continue multi-step work.
        // If the user explicitly enabled MCP servers for this session, bypass
        // the intent gate entirely — the user opted in via the Connections UI.
        IReadOnlyList<ToolDefinition> tools;
        if (turn.Round > 0 || turn.ForceChecks || AlwaysOfferTools || _sessionHasUsedTools || HasActiveMcpServers())
        {
            // Tool-use rounds, sessions that already used tools, and sessions
            // with MCP servers enabled always get the full tool list.
            tools = FilterToolsForModel(allTools, turn.McpToolFilter);
        }
        else if (turn.Round == 0)
        {
            if (_intentGate is not null)
            {
                var gateResult = await _intentGate.ClassifyAsync(
                    turn.UserMessage, _history.Count / 2, ct).ConfigureAwait(false);

                // Phase 158: people can turn the question off; the message then goes to the model with the tools on offer.
                var unclear = gateResult.NeedsClarification;
                // Only for a conversation's first message: later, "yes" or "run" answers what came before.
                var askFirst = unclear && _history.Count == 1 && SessionContext.Current?.IntentCheck != false;
                if (askFirst)
                {
                    // The question is the whole reply; the model is called once they have answered.
                    var question = gateResult.SuggestedClarification ?? "Could you clarify what you'd like me to do?";
                    yield return new RuntimeEvent.ClarificationNeeded(question);
                    _history.Add(InputMessage.AssistantText(question));
                    await AppendSessionEntryAsync("assistant", question, ct).ConfigureAwait(false);
                    turn.Usage.Answered = true;
                    turn.Ended = true;
                    yield return new RuntimeEvent.TurnComplete("end_turn", 0, 0, Model);
                    yield break;
                }

                if (!unclear && gateResult.Narration is not null)
                    yield return new RuntimeEvent.IntentNarrated(gateResult.Narration);

                tools = gateResult.RequiresTools || unclear
                    ? FilterToolsForModel(allTools, turn.McpToolFilter)
                    : [];
            }
            else
            {
                // Legacy fallback — will be removed once IIntentGate is fully validated.
                tools = LooksLikeToolRequest(turn.UserMessage)
                    ? FilterToolsForModel(allTools, turn.McpToolFilter)
                    : [];
            }
        }
        else
        {
            tools = FilterToolsForModel(allTools, turn.McpToolFilter);
        }
        tools = WithAttachmentTool(tools, turn.HasFiles);
        // Inject the MCP hint into _systemPrompt exactly once per session the
        // first time MCP servers are active. Baking it in (rather than
        // appending per-turn) keeps the system prompt stable so the provider
        // can cache it on all subsequent turns.
        if (Interlocked.CompareExchange(ref _mcpHintInjected, 1, 0) == 0)
        {
            string? hint = null;
#pragma warning disable CA1031 // BuildMcpHint can throw anything; hint injection is best-effort
            try { hint = BuildMcpHint(); }
            catch (Exception ex) { LogMcpHintFailed(_logger, ex); }
#pragma warning restore CA1031
            if (hint is not null)
                _systemPrompt += hint;
        }

        // Phase 116 D+E — per-turn knowledge addendum.
        // Routed items are injected as an extra text block prepended to the
        // current user message. _history is NOT mutated; the addendum only
        // travels to the LLM for this turn and is never stored in session_entries.
        // Phase 148: compact before sending when the request is already past the threshold
        // (a long tool result can put it there between replies).
        if (await MaybeCompactHistoryAsync(ConversationCompaction.EstimateTokens(_history, _systemPrompt), turn.Usage, ct).ConfigureAwait(false) is { } preSend)
            yield return preSend;

        if (turn.Round == 0 && _knowledgeRouter is not null)
        {
            Prompt.KnowledgeSelection? selection = null;
#pragma warning disable CA1031
            try
            {
                selection = await _knowledgeRouter.SelectAsync(turn.UserMessage, ct: ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogKnowledgeRoutingFailed(_logger, ex);
            }
#pragma warning restore CA1031
            if (selection is { IsEmpty: false })
                turn.KnowledgeAddendum = BuildKnowledgeAddendum(selection);
        }

        var request = new MessagesRequest(
            Model,
            CapMaxTokens(Model, SessionContext.Current?.MaxTokens ?? _config.MaxTokens),
            MessagesForRequest(turn.RequestMessage, turn.KnowledgeAddendum, turn.FinishNow))
        {
            System = _systemPrompt + turn.WorkNote + turn.FolderNote + turn.LibraryNote + (SessionContext.Current?.ReplyCharts == true ? ChartPrompt.Text + FormPrompt.Text + FollowUpPrompt.Text : string.Empty),
            Tools = tools.Count > 0 ? tools : null,
            Stream = true,   // runtime always uses streaming internally
            WebSearch = SessionContext.Current?.WebSearch ?? _config.WebSearchOverride,
        };

        // Phase 138: no provider is active (e.g. the saved one isn't enabled for this
        // workspace). Say so instead of sending the request to any endpoint.
        if (_config.InactiveProviderReason is { } inactiveReason)
        {
            yield return new RuntimeEvent.RuntimeError(inactiveReason);
            turn.Ended = true;
            yield break;
        }

        // Sovrant never picks a model for anyone: with none chosen, say so and send nothing.
        if (string.IsNullOrWhiteSpace(request.Model))
        {
            yield return new RuntimeEvent.RuntimeError(NoModelReason);
            turn.Ended = true;
            yield break;
        }

        // RouteAsync can throw if all providers are unhealthy.
        // Catch outside yield (yield-in-try/catch is not permitted in iterators).
        Sovrant.Api.Providers.ILlmProvider? provider = null;
        string? routingError = null;
        try
        {
            provider = await _router.RouteAsync(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidOperationException ex) { routingError = ex.Message; }

        if (routingError is not null)
        {
            yield return new RuntimeEvent.RuntimeError(routingError);
            turn.Ended = true;
            yield break;
        }

        if (provider is null)
        {
            yield return new RuntimeEvent.RuntimeError("No provider available after routing.");
            turn.Ended = true;
            yield break;
        }
        var resolvedProvider = provider;
        LogProviderSelected(_logger, resolvedProvider.Name);

        // Emit model/provider info immediately so UIs can show it before text streams.
        if (turn.Round == 0)
            yield return new RuntimeEvent.ModelSelected(Model, FriendlyProviderName(resolvedProvider), _engine?.Name);

        var llmSw = Stopwatch.StartNew();

        var reply = new ModelReply();
        await foreach (var ev in StreamReplyAsync(resolvedProvider, request, reply, ct).ConfigureAwait(false))
        {
            // Text before and after tool calls is separate paragraphs, not one run-on sentence.
            if (ev is RuntimeEvent.TextChunk && turn.SeparateText)
                yield return new RuntimeEvent.TextChunk("\n\n");
            turn.SeparateText = false;
            yield return ev;
        }

        llmSw.Stop();
        turn.Usage.Add(reply);
        turn.TextShown |= reply.HasText;
        turn.SeparateText = turn.TextShown;

        if (reply.Cancelled || !reply.Success)
        {
            // The person saw this text, so it stays in the conversation.
            await SaveReplyTextAsync(reply.Text, turn.Usage, resolvedProvider, CancellationToken.None).ConfigureAwait(false);
            if (reply.Text.Length > 0)
                _history.Add(InputMessage.AssistantText(reply.Text));
        }

        if (reply.Cancelled)
        {
            turn.OriginalCt.ThrowIfCancellationRequested();
            turn.TimedOut = turn.Ended = true;
            yield break;
        }

        await _router.RecordResultAsync(
            resolvedProvider.Name, reply.Success, llmSw.Elapsed.TotalMilliseconds, ct).ConfigureAwait(false);

        if (!reply.Success)
        {
            turn.Ended = true;
            yield break;
        }

        var assistantText = reply.Text;

        if (!string.IsNullOrEmpty(assistantText))
        {
            await SaveReplyTextAsync(assistantText, turn.Usage, resolvedProvider, ct).ConfigureAwait(false);

            // Phase 87 Track A — detect and auto-save long fenced code blocks
            // that the model dumped in chat instead of calling Artifact.write.
            if (ArtifactToolRegistered())
            {
                var fenceLines = LongestFencedBlockLines(assistantText);
                if (fenceLines >= ContentDisciplineFenceThreshold)
                {
                    LogContentDisciplineMiss(_logger, fenceLines, _sessionId);
                    if (_artifactStore != null)
                    {
                        await foreach (var autoEv in AutoSaveFencedBlocksAsync(assistantText, ct).ConfigureAwait(false))
                            yield return autoEv;
                    }
                }
            }
        }

        // Any tool call is run, whatever the reply's stop reason: not every provider reports "tool_use". The
        // exceptions are a reply the provider refused, and calls made after being told to finish without tools.
        turn.ToolCalls = turn.FinishNow is null && reply.StopReason is not ("refusal" or "content_filter") ? reply.ToolCalls() : [];
        var replyBlocks = new List<InputContentBlock>(turn.ToolCalls.Count + 1);
        if (assistantText.Length > 0 || turn.ToolCalls.Count == 0)
            replyBlocks.Add(new InputContentBlock.TextBlock(assistantText));
        replyBlocks.AddRange(turn.ToolCalls.Select(t => new InputContentBlock.ToolUseBlock(t.Id, t.Name, t.Input)));
        _history.Add(new InputMessage("assistant", replyBlocks));

        // Compact history if approaching token limit
        if (reply.InputTokens > 0
            && await MaybeCompactHistoryAsync(reply.InputTokens, turn.Usage, ct).ConfigureAwait(false) is { } compacted)
            yield return compacted;

        if (turn.ToolCalls.Count == 0 && reply.StopReason is not ("refusal" or "content_filter") && MustCheck(turn))
        {
            await foreach (var ev in RunChecksAsync(turn, ct).ConfigureAwait(false))
                yield return ev;
            if (turn.Ended) yield break;
            if (turn.CheckFailure is { } failed)
            {
                // Another round: the model reads what failed and fixes it.
                _history.Add(InputMessage.UserText(failed));
                turn.Round++;
                yield return new RuntimeEvent.TextChunk(turn.TextShown ? "\n\n" + turn.CheckNote : turn.CheckNote!);
                turn.TextShown = turn.SeparateText = true;
                yield break;
            }
        }

        if (turn.ToolCalls.Count == 0)
        {
            turn.Usage.Answered = true;
            if (turn.FinishNow is not null && assistantText.Length == 0)
            {
                yield return new RuntimeEvent.RuntimeError(turn.Round >= turn.MaxRounds
                    ? $"Maximum tool rounds ({turn.MaxRounds}) reached."
                    : "The model kept making the same tool call and gave no answer. Try rephrasing the request, or another model.");
                turn.Ended = true;
                yield break;
            }

            if (reply.StopReason == "max_tokens" && assistantText.Length > 0)
                yield return new RuntimeEvent.TextChunk(CutOffNote);

            if (turn.Instructions is { } followed && !AlwaysOfferTools)
                yield return new RuntimeEvent.InstructionsFollowed(turn.Working!.Path, followed.FileName, followed.Text, followed.Cut);

            turn.Stopwatch.Stop();
            LogTurnComplete(_logger, turn.Stopwatch.ElapsedMilliseconds, turn.Usage.InputTokens, turn.Usage.OutputTokens);
            yield return new RuntimeEvent.TurnComplete(
                turn.FinishNow is null ? reply.StopReason : "end_turn",
                turn.Usage.InputTokens,
                turn.Usage.OutputTokens,
                Model: Model,
                ProviderName: FriendlyProviderName(resolvedProvider));
            // Stop hook is fire-and-forget — agent does not wait for it.
            _ = _hookRunner.RunAsync(
                HookEvent.Stop,
                new HookContext(HookEvent.Stop, SessionId, StopReason: reply.StopReason),
                CancellationToken.None)
                .ContinueWith(static t => { if (t.IsFaulted) _ = t.Exception; }, TaskScheduler.Default);
            turn.Ended = true;
            yield break;
        }

        _sessionHasUsedTools = true;
    }

    /// <summary>Runs one tool the model asked for, with every check, and adds its result to <see cref="TurnState.Results"/>.</summary>
    private async IAsyncEnumerable<RuntimeEvent> RunToolAsync(TurnState turn, ToolCall tu, [EnumeratorCancellation] CancellationToken ct)
    {
        if (tu.Problem is { } problem)
        {
            yield return new RuntimeEvent.ToolUseRequested(tu.Id, tu.Name, tu.Input);
            yield return new RuntimeEvent.ToolResult(tu.Id, tu.Name, problem, IsError: true);
            turn.Results.Add((problem, true));
            await AppendSessionEntryAsync("tool_result", problem, ct,
                toolName: tu.Name, toolUseId: tu.Id, isError: true).ConfigureAwait(false);
            yield break;
        }

        if (tu.Name == Tools.ToolGroups.LoaderName || OffGroupOf(tu.Name) is not null)
        {
            var (output, isError, needed) = OffGroupOf(tu.Name) is { } off ? (OffMessage(off), true, off) : LoadToolGroup(tu);
            yield return new RuntimeEvent.ToolUseRequested(tu.Id, tu.Name, tu.Input);
            yield return new RuntimeEvent.ToolResult(tu.Id, tu.Name, output, isError);
            if (needed is not null)
                yield return new RuntimeEvent.ToolGroupNeeded(needed.Id, needed.Name);
            turn.Results.Add((output, isError));
            await SaveToolGroupsAsync(ct).ConfigureAwait(false);
            await AppendSessionEntryAsync("tool_result", output, ct,
                toolName: tu.Name, toolUseId: tu.Id, isError: isError).ConfigureAwait(false);
            yield break;
        }

        // PreToolUse: blocking in strict profile — abort tool if any hook exits non-zero.
        var preCtx = new HookContext(HookEvent.PreToolUse, SessionId,
            ToolName: tu.Name, ToolInput: tu.Input.ToString());
        var allowed = await _hookRunner.RunAsync(HookEvent.PreToolUse, preCtx, ct).ConfigureAwait(false);
        if (!allowed)
        {
            const string blockedMsg = "Blocked by PreToolUse hook.";
            yield return new RuntimeEvent.PermissionDenied(tu.Name, blockedMsg);
            turn.Results.Add((blockedMsg, true));
            await AppendSessionEntryAsync("tool_result", blockedMsg, ct,
                toolName: tu.Name, toolUseId: tu.Id, isError: true).ConfigureAwait(false);
            yield break;
        }

        // Phase 87 Track D — for scope-aware tools (Artifact + Document*),
        // inject workspace_id, project_id, and run_id from the runtime if
        // the LLM omitted them. Without this the tool falls back to its
        // own default and an artifact can land outside the user's
        // personal workspace.
        var toolInput = await AugmentScopeIfNeededAsync(tu.Name, tu.Input, ct).ConfigureAwait(false);

        yield return new RuntimeEvent.ToolUseRequested(tu.Id, tu.Name, toolInput);

        GiveRoomForFileWork(turn, tu.Name);
        LogToolDispatched(_logger, tu.Name);
        var toolSw = Stopwatch.StartNew();

        ToolExecutionResult? execResult = null;
        Mcp.Views.IntegrationViews.Capture? offered = null;
        try
        {
            execResult = await RunInFlow(turn.Flow, () =>
            {
                Checks.CommandRun.Current = turn.CheckRun;
                if (SessionContext.Current?.ReplyViews == true) offered = Mcp.Views.IntegrationViews.Listen();
                return _toolExecutor.ExecuteAsync(tu.Name, toolInput, ct);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!turn.OriginalCt.IsCancellationRequested)
        {
            turn.TimedOut = turn.Ended = true;
        }

        if (execResult is null)
            yield break;

        toolSw.Stop();
        LogToolResult(_logger, tu.Name, toolSw.ElapsedMilliseconds, execResult.IsError);

        // Step C: sanitize the tool output once before it reaches the UI, history,
        // session_entries, or hooks. PII in file content, web responses, and shell
        // output is replaced with deterministic placeholders here so it never
        // appears in storage or in subsequent LLM context.
        var toolOutput = _sanitizer?.SanitizeRawText(execResult.Output) ?? execResult.Output;

        yield return new RuntimeEvent.ToolResult(tu.Id, tu.Name, toolOutput, execResult.IsError);

        if (!execResult.IsError && offered?.View is { } view)
            yield return new RuntimeEvent.ViewOffered(tu.Id, view);

        if (!execResult.IsError && PlanSteps.After(tu.Name, tu.Input, toolOutput) is { } plan)
            yield return new RuntimeEvent.PlanUpdated(plan);

        // Stop also ends an approval that was waiting; the person didn't refuse it.
        if (!execResult.Success && !ct.IsCancellationRequested
            && toolOutput.Contains("denied", StringComparison.OrdinalIgnoreCase))
            yield return new RuntimeEvent.PermissionDenied(tu.Name, toolOutput);

        // PostToolUse / PostToolUseFailure: fire-and-forget.
        var postEvent = execResult.IsError ? HookEvent.PostToolUseFailure : HookEvent.PostToolUse;
        var postCtx = new HookContext(postEvent, SessionId,
            ToolName: tu.Name,
            ToolOutput: toolOutput,
            FilePath: TryExtractFilePath(tu.Input),
            IsError: execResult.IsError);
        _ = _hookRunner.RunAsync(postEvent, postCtx, CancellationToken.None)
            .ContinueWith(static t => { if (t.IsFaulted) _ = t.Exception; }, TaskScheduler.Default);

        turn.Results.Add((toolOutput, execResult.IsError));

        await AppendSessionEntryAsync("tool_result", toolOutput, ct,
            toolName: tu.Name, toolUseId: tu.Id, isError: execResult.IsError)
            .ConfigureAwait(false);

        // The same call failing the same way two rounds running, or an internal failure (a database error,
        // for example), is nothing the model can fix by trying again. A call that fails again after other
        // work, such as a build after an edit, is normal.
        if (execResult.IsError
            && (execResult.Output.StartsWith("[INTERNAL_ERROR]", StringComparison.Ordinal)
                || (turn.LastErrors.TryGetValue(tu.Key, out var before) && before == toolOutput)))
        {
            LogInternalErrorRepeat(_logger, tu.Name, SessionId);
            turn.RepeatedFailure ??= $"Aborted: tool '{tu.Name}' failed deterministically. "
                + (toolOutput.Length > 400 ? toolOutput[..399] + "…" : toolOutput);
        }
    }

    /// <summary>After all tools of a round ran: hands the results to the model. Returns an error when the turn has to stop.</summary>
    private string? FinishRound(TurnState turn)
    {
        // Append ONE tool-result InputContentBlock per tool call so the LLM receives correctly
        // paired tool_call_id → tool_result associations (OpenAI requires 1:1 pairing).
        _history.Add(new InputMessage("user", turn.ToolCalls
            .Select((t, i) => (InputContentBlock)new InputContentBlock.ToolResultBlock(
                t.Id, [new ToolResultContentBlock.TextBlock(turn.Results[i].Output)], turn.Results[i].IsError))
            .ToList()));

        if (turn.RepeatedFailure is not null)
        {
            turn.Ended = true;
            return turn.RepeatedFailure;
        }

        turn.LastErrors.Clear();
        for (var i = 0; i < turn.ToolCalls.Count; i++)
        {
            if (turn.Results[i].IsError)
                turn.LastErrors[turn.ToolCalls[i].Key] = turn.Results[i].Output;
        }

        // Some models get stuck asking for the same thing. Only the same calls giving the same results
        // count: reading three files in a row is work, reading one file three times is not.
        var thisRound = string.Join('\n', turn.ToolCalls.Select((t, i) => $"{t.Key}|{turn.Results[i].Output}"));
        turn.SameRounds = thisRound == turn.LastRound ? turn.SameRounds + 1 : 1;
        turn.LastRound = thisRound;
        if (turn.SameRounds >= MaxRepeatedToolCalls)
        {
            LogToolCallLoop(_logger, turn.ToolCalls[0].Name, turn.SameRounds, SessionId);
            turn.FinishNow = "You have made the same tool call several times and got the same result each time.";
        }

        turn.Round++;
        return null;
    }

    /// <summary>Shown after a reply that reached the model's output limit.</summary>
    internal const string CutOffNote = "\n\n*This reply was cut off at the length limit. Say \"continue\" for the rest.*";

    /// <summary>Saved after work that was stopped, so the model knows about it and the person can say "continue".</summary>
    internal const string StoppedNote = "*(This reply was stopped before it was finished.)*";

    /// <summary>
    /// The history as sent for one request: the turn's knowledge goes in front of the person's message, and the reason
    /// to finish now after the last tool results. Neither is kept in the history.
    /// </summary>
    private List<InputMessage> MessagesForRequest(InputMessage requestMessage, string? knowledge, string? finishNow)
    {
        var messages = new List<InputMessage>(_history);
        if (!string.IsNullOrEmpty(knowledge))
        {
            // Not there any more when the history was summarised during this turn.
            var at = messages.FindLastIndex(m => ReferenceEquals(m, requestMessage));
            if (at >= 0)
                messages[at] = new InputMessage(requestMessage.Role, [new InputContentBlock.TextBlock(knowledge), .. requestMessage.Content]);
        }
        if (finishNow is not null)
        {
            messages[^1] = new InputMessage(messages[^1].Role, [.. messages[^1].Content, new InputContentBlock.TextBlock(
                finishNow + " Don't call any more tools. Answer now with what you have, and say what is left to do.")]);
        }
        return messages;
    }

    private async Task SaveReplyTextAsync(string text, TurnUsage usage, Sovrant.Api.Providers.ILlmProvider provider, CancellationToken ct)
    {
        if (text.Length == 0) return;
        var (input, output) = usage.TakeUnsaved();
        await AppendSessionEntryAsync("assistant", text, ct, model: Model, provider: FriendlyProviderName(provider),
            inputTokens: input, outputTokens: output).ConfigureAwait(false);
    }

    /// <summary>
    /// After a turn that ended early, keeps the tool work it had finished. Without a reply behind it the next message
    /// would drop it with the request (see <see cref="DropUnansweredTail"/>), and "continue" would start from nothing.
    /// </summary>
    private async Task KeepFinishedWorkAsync()
    {
        if (_history.Count > 0 && _history[^1].Content.Any(b => b is InputContentBlock.ToolUseBlock))
            _history.RemoveAt(_history.Count - 1); // tool calls that never got results
        if (_history.Count == 0 || !_history[^1].Content.Any(b => b is InputContentBlock.ToolResultBlock))
            return;
        _history.Add(InputMessage.AssistantText(StoppedNote));
        await AppendSessionEntryAsync("assistant", StoppedNote, CancellationToken.None, model: Model).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public void Reset() => _history.Clear();

    /// <summary>
    /// Removes a request that never got a reply from the end of the history, together with any
    /// half-finished tool exchange from that failed turn (a tool call without its result can't be
    /// sent back to a provider anyway). Without this, a model sees old unanswered requests and acts on
    /// them when the person later says something unrelated — e.g. "are you here?" producing a PDF
    /// requested weeks earlier in a turn that had failed. The messages stay in the saved conversation
    /// (and on screen); they just aren't part of what the model is asked to respond to.
    /// </summary>
    private void DropUnansweredTail()
    {
        while (_history.Count > 0)
        {
            var last = _history[^1];
            var unanswered = last.Role == "user"
                || (last.Role == "assistant" && last.Content.Any(b => b is InputContentBlock.ToolUseBlock));
            if (!unanswered) break;
            _history.RemoveAt(_history.Count - 1);
        }
    }

    /// <summary>
    /// Phase 148 — summarises the older part of <see cref="_history"/> once a request reaches
    /// 75% of the model's context window (or the configured threshold; see
    /// <see cref="ConversationCompaction.Threshold"/>). The newest messages stay word for word,
    /// tool calls are never separated from their results, and the first request, the request being
    /// worked on, an approved plan and the latest tool error are kept word for word in the summary.
    /// The summary is saved so a reopened conversation sends it instead of the full history.
    /// The summary uses the conversation's own model: another model could be one this person isn't
    /// allowed to use, or cost money they didn't choose to spend.
    /// Returns the event to show in the chat, or null when nothing was compacted.
    /// </summary>
    private async Task<RuntimeEvent.HistoryCompacted?> MaybeCompactHistoryAsync(int inputTokens, TurnUsage usage, CancellationToken ct)
    {
        var threshold = ConversationCompaction.Threshold(
            _compaction.Current.Threshold,
            _capabilityRegistry?.GetCapabilities(Model).MaxContext,
            Config.EnvBackedSettings.LockedBy(WorkspaceSettingsKeys.CompactThreshold) is not null);
        if (threshold <= 0 || inputTokens < threshold) return null;

        var cutPoint = ConversationCompaction.ChooseCut(_history, threshold);
        if (cutPoint < 2) return null;

        // Allow hooks to save state before context is lost.
        await _hookRunner.RunAsync(
            HookEvent.PreCompact,
            new HookContext(HookEvent.PreCompact, SessionId, InputTokens: inputTokens),
            ct).ConfigureAwait(false);

        var summarised = _history.GetRange(0, cutPoint);
        var toKeep = _history.GetRange(cutPoint, _history.Count - cutPoint);

        var summaryRequest = new MessagesRequest(
            Model,
            2048,
            [InputMessage.UserText(
                "Summarise the following conversation history in 3-5 concise paragraphs. " +
                "Preserve all key facts, file paths, decisions, and technical context:\n\n" +
                ConversationCompaction.Describe(summarised))])
        {
            System = "You are a concise technical summariser. Preserve important details.",
            Stream = true,
        };

        try
        {
            var provider = await _router.RouteAsync(summaryRequest, ct).ConfigureAwait(false);
            var reply = new ModelReply();
            await foreach (var _ in ReadReplyAsync(provider, summaryRequest, reply, ct).ConfigureAwait(false)) { }
            usage.Add(reply);
            ct.ThrowIfCancellationRequested();

            var summaryText = reply.Text.Trim();
            if (!reply.Success || summaryText.Length == 0) return null;

            var pins = ConversationCompaction.Pin(summarised, toKeep, _compactionPins);
            var summaryMessage = ConversationCompaction.SummaryMessage(summaryText, pins);
            var rebuilt = ConversationCompaction.Rebuild(summaryMessage, toKeep);
            _history.Clear();
            _history.AddRange(rebuilt);
            _compactionPins = pins;

            LogCompacted(_logger, SessionId, cutPoint, inputTokens);

            await AppendSessionEntryAsync(ConversationCompaction.EntryRole,
                ConversationCompaction.Serialize(new CompactionRecord(
                    summaryMessage, ConversationCompaction.SavedEntryCount(toKeep), cutPoint, inputTokens, pins)),
                ct).ConfigureAwait(false);

            return new RuntimeEvent.HistoryCompacted(cutPoint);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRequestFailed(_logger, $"Compaction failed (non-fatal): {ex.Message}");
            return null;
        }
    }

    private static readonly HashSet<string> s_scopeAwareTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "Artifact",
        "DocumentGenerate",
        "DocumentFromTemplate",
        "DocumentPackage",
        "CodeCreate",
        "CodeCreateMulti",
        "CodeValidate",
    };

    /// <summary>
    /// Phase 87 Track D — for scope-aware tools, fills in workspace_id,
    /// project_id, and run_id when the LLM omitted them. Pure: returns a new
    /// <see cref="JsonElement"/> when augmentation is needed; otherwise
    /// returns the original.
    /// </summary>
    internal async Task<JsonElement> AugmentScopeIfNeededAsync(string toolName, JsonElement input, CancellationToken ct)
    {
        if (!s_scopeAwareTools.Contains(toolName))
            return input;

        if (input.ValueKind != JsonValueKind.Object)
            return input;

        var hasWorkspace = input.TryGetProperty("workspace_id", out var wsProp) && wsProp.ValueKind == JsonValueKind.String;
        var hasProject = input.TryGetProperty("project_id", out var projProp) && projProp.ValueKind == JsonValueKind.String;
        var hasRun = input.TryGetProperty("run_id", out var runProp) && runProp.ValueKind == JsonValueKind.String;

        var resolvedUserId = OwnerUserId is { Length: > 0 } u ? u : WorkspaceIdentity.CurrentUserId;
        // Read from the reply's field: an async stream doesn't carry LibraryReply past a yield.
        var filed = _replyLibraryChat?.ProjectId is null ? null : _replyLibraryChat;
        var defaultWorkspace = filed?.WorkspaceId
            ?? Environment.GetEnvironmentVariable("SOVRANT_WORKSPACE_ID")
            ?? WorkspaceIdentity.DefaultPersonalFor(resolvedUserId);
        var defaultProject = filed?.ProjectId
            ?? Environment.GetEnvironmentVariable("SOVRANT_PROJECT_ID")
            ?? Artifacts.ArtifactScope.DefaultProjectId;

        // Security: the model must not be able to target another user's artifacts by
        // supplying someone else's workspace_id. When a workspace service is available
        // (shared servers), verify the caller is a member of the requested workspace;
        // if not, ignore the supplied workspace/project and fall back to the caller's
        // own default. Single-user Desktop has no service and is unaffected.
        var overrideWorkspace = false;
        if (hasWorkspace && _workspaceService is not null)
        {
            var requested = wsProp.GetString();
            if (!string.IsNullOrEmpty(requested) && !string.Equals(requested, defaultWorkspace, StringComparison.Ordinal))
            {
                var isMember = await _workspaceService.IsMemberAsync(requested, resolvedUserId, ct).ConfigureAwait(false);
                if (!isMember)
                {
                    overrideWorkspace = true;
                    LogScopeOverride(_logger, requested, resolvedUserId);
                }
            }
        }

        // Being in the workspace isn't enough: a named project has to be in it and open to the caller.
        var overrideProject = false;
        if (hasProject && filed is null && !overrideWorkspace && _projectService is not null)
        {
            var requested = projProp.GetString();
            if (!string.IsNullOrEmpty(requested)
                && !string.Equals(requested, defaultProject, StringComparison.Ordinal)
                && !string.Equals(requested, Artifacts.ArtifactScope.DefaultProjectId, StringComparison.Ordinal))
            {
                var workspace = hasWorkspace ? wsProp.GetString() : defaultWorkspace;
                var project = await _projectService.GetAsync(requested, ct).ConfigureAwait(false);
                if (project?.WorkspaceId != workspace
                    || !await _projectService.HasAccessAsync(requested, resolvedUserId, ct).ConfigureAwait(false))
                {
                    overrideProject = true;
                    LogProjectOverride(_logger, requested, resolvedUserId);
                }
            }
        }

        // A conversation filed in a project keeps its files there, whatever the model was told when it started.
        if (hasWorkspace && hasProject && hasRun && !overrideWorkspace && !overrideProject && filed is null)
            return input;

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            // Re-write the scope keys ourselves, so a model-supplied value can't survive
            // as a duplicate; copy every other property through unchanged.
            foreach (var prop in input.EnumerateObject())
            {
                if (prop.NameEquals("workspace_id") || prop.NameEquals("project_id") || prop.NameEquals("run_id"))
                    continue;
                prop.WriteTo(writer);
            }

            var finalWorkspace = (!hasWorkspace || overrideWorkspace || filed is not null) ? defaultWorkspace : wsProp.GetString()!;
            // A foreign workspace drags its project id with it, so reset the project too.
            var finalProject = (!hasProject || overrideWorkspace || overrideProject || filed is not null) ? defaultProject : projProp.GetString()!;
            var finalRun = hasRun ? runProp.GetString() : _sessionId;

            writer.WriteString("workspace_id", finalWorkspace);
            writer.WriteString("project_id", finalProject);
            if (!string.IsNullOrEmpty(finalRun)) writer.WriteString("run_id", finalRun);
            writer.WriteEndObject();
        }

        var doc = JsonDocument.Parse(buffer.ToArray());
        return doc.RootElement.Clone();
    }

    // Phase 87 Track A — count code-fence lines in the assistant's chat output
    // and return the longest single fenced block. Used to detect when the
    // model dumped file-shaped content into chat instead of writing through
    // the Artifact tool.
    private const int ContentDisciplineFenceThreshold = 30;

    private async Task<string> AppendSessionEntryAsync(
        string role,
        string content,
        CancellationToken ct,
        string? model = null,
        string? provider = null,
        int inputTokens = 0,
        int outputTokens = 0,
        string? toolName = null,
        string? toolUseId = null,
        bool isError = false)
    {
        var entry = new SessionEntry(
            Id: Guid.NewGuid().ToString("N"),
            Timestamp: DateTimeOffset.UtcNow,
            Role: role,
            Content: content)
        {
            Model = model,
            Provider = provider,
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            ToolName = toolName,
            ToolUseId = toolUseId,
            IsError = isError,
        };

        await _sessionStore.AppendAsync(SessionId, entry, _ownerUserId, ct).ConfigureAwait(false);
        return entry.Id;
    }

    /// <summary>
    /// Sends the waiting files that go with this message, and lists every file of the chat for the model
    /// (Phase 146 step 2).
    /// </summary>
    private async Task<(string Note, List<ChatFiles.AttachedFile> Files)> AttachFilesAsync(string messageId, CancellationToken ct)
    {
        if (_chatFiles is null)
            return (string.Empty, []);
        var chatId = SessionContext.Current?.SessionId ?? _sessionId;
        var withMessage = ChatFiles.TurnFiles.Current;
        if (withMessage.Count > 0)
            await _chatFiles.MarkSentAsync(chatId, withMessage, messageId, ct).ConfigureAwait(false);
        var files = (await _chatFiles.ListAsync(chatId, ct).ConfigureAwait(false))
            .Where(f => f.Sent)
            .Select((f, i) => new ChatFiles.AttachedFile(i + 1, f, _chatFiles.PathOf(chatId, f)))
            .ToList();
        return (ChatFiles.AttachedFiles.Note(files, withMessage, _chatFiles.Extractors), files);
    }

    /// <summary>The reading tool for attached files is offered in a chat that has some, whatever else is offered, and nowhere else.</summary>
    private static IReadOnlyList<ToolDefinition> WithAttachmentTool(IReadOnlyList<ToolDefinition> tools, bool hasFiles)
    {
        var others = tools.Where(t => t.Name != ChatFiles.AttachedFiles.ToolName);
        return hasFiles ? [.. others, ChatFiles.AttachedFiles.Definition] : [.. others];
    }

    /// <summary>Records what the turn used, once. Null when there is no cost to show.</summary>
    private async Task<RuntimeEvent.TurnCost?> RecordUsageAsync(TurnUsage usage)
    {
        if (usage.Recorded || usage.InputTokens + usage.OutputTokens == 0) return null;
        usage.Recorded = true;
        var record = _costFacade?.RecordTurn(
            _sessionId, Model, usage.InputTokens, usage.OutputTokens,
            new CostHints { CacheReadTokens = usage.CacheReadTokens, CacheWriteTokens = usage.CacheWriteTokens });

        // Phase 150: the same turn under its person, which the usage charts add up. A stopped turn counts too.
        if (_usageStore is not null)
        {
            try
            {
                await _usageStore.RecordAsync(
                    new TokenUsageRecord(
                        SessionId, Model, usage.InputTokens, usage.OutputTokens, record?.EstimatedUsd,
                        UserId: OwnerUserId ?? Auth.AmbientPrincipal.Current?.UserId,
                        CachedTokens: usage.CacheReadTokens),
                    CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // A chart missing one turn is better than a reply that fails because of it.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogUsageNotSaved(_logger, ex);
            }
        }

        return record is null ? null : new RuntimeEvent.TurnCost(record.EstimatedUsd, record.Source);
    }

    private static string? TryExtractFilePath(JsonElement input)
    {
        foreach (var prop in new[] { "path", "file_path", "filepath" })
        {
            if (input.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String)
                return val.GetString();
        }
        return null;
    }
}
