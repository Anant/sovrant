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
using Sovrant.Api.Capabilities;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Tools;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Conversation;

/// <summary>
/// Drives an agentic loop: sends messages to the LLM, handles tool use, persists the session,
/// and streams <see cref="RuntimeEvent"/>s to the caller.
/// </summary>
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
    private string Model => SessionContext.Current?.Model is { Length: > 0 } m ? m : _config.Model;
    private readonly ILogger<ConversationRuntime> _logger;
    private readonly IHookRunner _hookRunner;
    private readonly MemoryInjector? _memoryInjector;
    private readonly Workspaces.IWorkspaceService? _workspaceService;
    private readonly IModelCapabilityRegistry? _capabilityRegistry;
    private readonly Governance.IIntentGate? _intentGate;
    private readonly Metrics.CostModelLoggerFacade? _costFacade;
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
        Folders.IFolderService? folders = null)
    {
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
        _history.Clear();

        var entries = await _sessionStore.LoadAsync(sessionId, ownerUserId, ct).ConfigureAwait(false);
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

    /// <summary>Starts <paramref name="work"/> with the async-local state of <paramref name="flow"/>.</summary>
    private static Task<T> RunInFlow<T>(ExecutionContext? flow, Func<Task<T>> work)
    {
        if (flow is null)
            return work();
        Task<T>? started = null;
        ExecutionContext.Run(flow, _ => started = work(), null);
        return started!;
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<RuntimeEvent> RunTurnAsync(
        string userMessage,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var turnSw = Stopwatch.StartNew();
        LogTurnStart(_logger, SessionId, Model);

        // Ambient logging scope — session_id and model appear on every log line within this turn.
        using var sessionScope = _logger.BeginScope(
            new Dictionary<string, object?> { ["session_id"] = SessionId, ["model"] = Model });

        // Phase 87 Track E — fresh "always allow this turn" approval set for
        // each turn. Disposed when the turn ends (including early returns).
        using var approvalScope = _approvalCache?.BeginTurn();

        // A previous turn in this conversation that failed leaves its request at the end; drop it so
        // this message isn't read as a reminder to finish it.
        DropUnansweredTail();
        _history.Add(InputMessage.UserText(userMessage));
        await AppendSessionEntryAsync("user", userMessage, ct).ConfigureAwait(false);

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
        // The scopes above are async-local. After each event this method yields, it goes on in the caller's flow, where
        // they are not set, so tools run in the flow captured here.
        var turnFlow = ExecutionContext.Capture();

        // Read for every message: the person can change the folders between two of them.
        var folderNote = _folders is not null && HostToolsAvailable()
            ? Folders.FolderNote.For(await _folders.GetForChatAsync(SessionContext.Current?.OwnerUserId ?? _ownerUserId,
                SessionContext.Current?.SessionId ?? _sessionId, ct).ConfigureAwait(false))
            : string.Empty;

        var round = 0;
        var timedOut = false;
        IReadOnlySet<string>? mcpToolFilter = null; // Phase 116 G: set on round 0, reused per turn
        var consecutiveToolCalls = new Dictionary<string, int>(StringComparer.Ordinal);
        // Tracks (toolName|inputHash) → count for error results. If the same tool
        // is invoked with identical inputs and errors twice, we abort — it's a
        // deterministic failure the LLM cannot fix by retrying.
        var repeatedErrorCalls = new Dictionary<string, int>(StringComparer.Ordinal);
        var deterministicFailureDetected = false;
        string? deterministicFailureTool = null;
        string? deterministicFailureMessage = null;
        while (round < MaxToolRounds)
        {
            if (turnCts.IsCancellationRequested && !originalCt.IsCancellationRequested)
            {
                timedOut = true;
                break;
            }
            using var turnScope = _logger.BeginScope(
                new Dictionary<string, object?> { ["turn"] = round });

            if (round > 0)
                LogToolRound(_logger, round, MaxToolRounds, SessionId);

            var allTools = _toolRegistry.GetDefinitions();

            // Phase 116 G — on the first round, score MCP tools for this turn's intent
            // and build a per-turn allow-set. Subsequent tool rounds reuse the same filter.
            if (round == 0 && _knowledgeRouter is not null && _mcpClients is not null
                && _mcpClients.ToolToServer.Count > 0)
            {
                var mcpDefs = allTools
                    .Where(t => _mcpClients.ToolToServer.ContainsKey(t.Name))
                    .ToList();
                if (mcpDefs.Count > 0)
                {
                    var selected = _knowledgeRouter.SelectMcpTools(userMessage, mcpDefs);
                    // Only apply the filter if it actually reduces the MCP tool set.
                    if (selected.Count < mcpDefs.Count)
                        mcpToolFilter = selected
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
            if (round > 0 || _sessionHasUsedTools || HasActiveMcpServers())
            {
                // Tool-use rounds, sessions that already used tools, and sessions
                // with MCP servers enabled always get the full tool list.
                tools = FilterToolsForModel(allTools, mcpToolFilter);
            }
            else if (round == 0)
            {
                if (_intentGate is not null)
                {
                    var gateResult = await _intentGate.ClassifyAsync(
                        userMessage, _history.Count / 2, ct).ConfigureAwait(false);

                    // Phase 158: people can turn the question off; the message then goes to the model with the tools on offer.
                    var unclear = gateResult.NeedsClarification;
                    var askFirst = unclear && SessionContext.Current?.IntentCheck != false;
                    if (askFirst)
                        yield return new RuntimeEvent.ClarificationNeeded(
                            gateResult.SuggestedClarification ?? "Could you clarify what you'd like me to do?");

                    if (!unclear && gateResult.Narration is not null)
                        yield return new RuntimeEvent.IntentNarrated(gateResult.Narration);

                    tools = gateResult.RequiresTools || (unclear && !askFirst)
                        ? FilterToolsForModel(allTools, mcpToolFilter)
                        : [];
                }
                else
                {
                    // Legacy fallback — will be removed once IIntentGate is fully validated.
                    tools = LooksLikeToolRequest(userMessage)
                        ? FilterToolsForModel(allTools, mcpToolFilter)
                        : [];
                }
            }
            else
            {
                tools = FilterToolsForModel(allTools, mcpToolFilter);
            }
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
            if (await MaybeCompactHistoryAsync(ConversationCompaction.EstimateTokens(_history, _systemPrompt), ct).ConfigureAwait(false) is { } preSend)
                yield return preSend;

            IReadOnlyList<InputMessage> messagesForRequest = _history;
            if (round == 0 && _knowledgeRouter is not null)
            {
                Prompt.KnowledgeSelection? selection = null;
#pragma warning disable CA1031
                try
                {
                    selection = await _knowledgeRouter.SelectAsync(userMessage, ct: ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    LogKnowledgeRoutingFailed(_logger, ex);
                }
#pragma warning restore CA1031
                if (selection is { IsEmpty: false })
                {
                    var addendum = BuildKnowledgeAddendum(selection);
                    if (addendum.Length > 0)
                    {
                        var withAddendum = new List<InputMessage>(_history);
                        var lastMsg = withAddendum[^1];
                        var blocks = new List<InputContentBlock>(lastMsg.Content.Count + 1)
                        {
                            new InputContentBlock.TextBlock(addendum),
                        };
                        blocks.AddRange(lastMsg.Content);
                        withAddendum[^1] = new InputMessage(lastMsg.Role, blocks);
                        messagesForRequest = withAddendum;
                    }
                }
            }

            var request = new MessagesRequest(
                Model,
                CapMaxTokens(Model, SessionContext.Current?.MaxTokens ?? _config.MaxTokens),
                messagesForRequest)
            {
                System = _systemPrompt + folderNote,
                Tools = tools.Count > 0 ? tools : null,
                Stream = true,   // runtime always uses streaming internally
                WebSearch = SessionContext.Current?.WebSearch ?? _config.WebSearchOverride,
            };

            // Phase 138: no provider is active (e.g. the saved one isn't enabled for this
            // workspace). Say so instead of sending the request to any endpoint.
            if (_config.InactiveProviderReason is { } inactiveReason)
            {
                yield return new RuntimeEvent.RuntimeError(inactiveReason);
                yield break;
            }

            // RouteAsync can throw if all providers are unhealthy.
            // Catch outside yield (yield-in-try/catch is not permitted in iterators).
            Sovrant.Api.Providers.ILlmProvider? provider = null;
            string? routingError = null;
            try
            {
                if (_router.IntentRoutingEnabled)
                {
                    var decision = await _router.RouteWithIntentAsync(request, ct).ConfigureAwait(false);
                    provider = decision.Provider;
                    if (decision.ResolvedModel is not null)
                        request = request with { Model = decision.ResolvedModel };
                }
                else
                {
                    provider = await _router.RouteAsync(request, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (InvalidOperationException ex) { routingError = ex.Message; }

            if (routingError is not null)
            {
                yield return new RuntimeEvent.RuntimeError(routingError);
                yield break;
            }

            if (provider is null)
            {
                yield return new RuntimeEvent.RuntimeError("No provider available after routing.");
                yield break;
            }
            var resolvedProvider = provider;
            LogProviderSelected(_logger, resolvedProvider.Name);

            // Emit model/provider info immediately so UIs can show it before text streams.
            // Use Model (the user's selected model) rather than request.Model
            // which may have been overridden by intent routing to a different tier.
            if (round == 0)
                yield return new RuntimeEvent.ModelSelected(Model, FriendlyProviderName(resolvedProvider));

            var llmSw = Stopwatch.StartNew();

            // Collect all streamed events (buffered to avoid yield-in-try/catch restriction)
            (List<RuntimeEvent> streamEvents, StreamAccumulation accumulated) collectResult = default;
            try
            {
                collectResult = await CollectStreamEventsAsync(resolvedProvider, request, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!originalCt.IsCancellationRequested)
            {
                timedOut = true;
                break;
            }
            var (streamEvents, accumulated) = collectResult;

            llmSw.Stop();

            // Yield the collected text/error events to the caller
            foreach (var ev in streamEvents)
                yield return ev;

            await _router.RecordResultAsync(
                resolvedProvider.Name, accumulated.Success, llmSw.Elapsed.TotalMilliseconds, ct).ConfigureAwait(false);

            if (!accumulated.Success)
                yield break;

            // Collect text content for session logging
            var assistantText = string.Join(string.Empty,
                accumulated.Blocks.OfType<OutputContentBlock.TextBlock>().Select(b => b.Text));

            if (!string.IsNullOrEmpty(assistantText))
            {
                await AppendSessionEntryAsync("assistant", assistantText,
                    ct, model: Model,
                    provider: FriendlyProviderName(resolvedProvider),
                    inputTokens: accumulated.InputTokens,
                    outputTokens: accumulated.OutputTokens)
                    .ConfigureAwait(false);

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

            // Build the assistant turn message (convert OutputContentBlock → InputContentBlock)
            var inputBlocks = ConvertToInputBlocks(accumulated.Blocks);
            _history.Add(new InputMessage("assistant", inputBlocks.Count > 0
                ? inputBlocks
                : [new InputContentBlock.TextBlock(string.Empty)]));

            // Compact history if approaching token limit
            if (accumulated.InputTokens > 0
                && await MaybeCompactHistoryAsync(accumulated.InputTokens, ct).ConfigureAwait(false) is { } compacted)
                yield return compacted;

            // Process tool use blocks
            var toolUseBlocks = accumulated.Blocks.OfType<OutputContentBlock.ToolUseBlock>().ToList();

            // Detect tool-call hallucination loops: if the model keeps calling the same tool
            // repeatedly (common with some models like Gemma 4), break the loop.
            if (toolUseBlocks.Count > 0 && accumulated.StopReason == "tool_use")
            {
                _sessionHasUsedTools = true;
                var currentTools = new HashSet<string>(toolUseBlocks.Select(t => t.Name), StringComparer.Ordinal);
                bool loopDetected = false;
                foreach (var name in currentTools)
                {
                    consecutiveToolCalls.TryGetValue(name, out var count);
                    consecutiveToolCalls[name] = count + 1;
                    if (count + 1 >= MaxRepeatedToolCalls)
                    {
                        LogToolCallLoop(_logger, name, count + 1, SessionId);
                        loopDetected = true;
                    }
                }
                // Clear counters for tools NOT called this round.
                foreach (var key in consecutiveToolCalls.Keys.Except(currentTools).ToList())
                    consecutiveToolCalls.Remove(key);

                if (loopDetected)
                {
                    // Break the loop — treat as end_turn with accumulated text.
                    turnSw.Stop();
                    LogTurnComplete(_logger, turnSw.ElapsedMilliseconds, accumulated.InputTokens, accumulated.OutputTokens);
                    yield return new RuntimeEvent.TurnComplete(
                        "end_turn", accumulated.InputTokens, accumulated.OutputTokens,
                        Model: Model, ProviderName: FriendlyProviderName(resolvedProvider));
                    var costEvt1 = RecordCostIfEnabled(accumulated.InputTokens, accumulated.OutputTokens);
                    if (costEvt1 is not null) yield return costEvt1;
                    yield break;
                }
            }
            else
            {
                consecutiveToolCalls.Clear();
            }

            if (toolUseBlocks.Count == 0 || accumulated.StopReason != "tool_use")
            {
                turnSw.Stop();
                LogTurnComplete(_logger, turnSw.ElapsedMilliseconds, accumulated.InputTokens, accumulated.OutputTokens);
                yield return new RuntimeEvent.TurnComplete(
                    accumulated.StopReason,
                    accumulated.InputTokens,
                    accumulated.OutputTokens,
                    Model: Model,
                    ProviderName: FriendlyProviderName(resolvedProvider));
                var costEvt2 = RecordCostIfEnabled(accumulated.InputTokens, accumulated.OutputTokens);
                if (costEvt2 is not null) yield return costEvt2;
                // Stop hook is fire-and-forget — agent does not wait for it.
                _ = _hookRunner.RunAsync(
                    HookEvent.Stop,
                    new HookContext(HookEvent.Stop, SessionId, StopReason: accumulated.StopReason),
                    CancellationToken.None)
                    .ContinueWith(static t => { if (t.IsFaulted) _ = t.Exception; }, TaskScheduler.Default);
                yield break;
            }

            // Execute all tool calls and collect results
            // Each tool call needs its own separate tool-result entry (required by OpenAI and Anthropic).
            var toolResultPairs = new List<(ToolResultContentBlock Content, bool IsError)>(toolUseBlocks.Count);
            foreach (var tu in toolUseBlocks)
            {
                // PreToolUse: blocking in strict profile — abort tool if any hook exits non-zero.
                var preCtx = new HookContext(HookEvent.PreToolUse, SessionId,
                    ToolName: tu.Name, ToolInput: tu.Input.ToString());
                var allowed = await _hookRunner.RunAsync(HookEvent.PreToolUse, preCtx, ct).ConfigureAwait(false);
                if (!allowed)
                {
                    const string blockedMsg = "Blocked by PreToolUse hook.";
                    yield return new RuntimeEvent.PermissionDenied(tu.Name, blockedMsg);
                    toolResultPairs.Add((new ToolResultContentBlock.TextBlock(blockedMsg), true));
                    await AppendSessionEntryAsync("tool_result", blockedMsg, ct,
                        toolName: tu.Name, toolUseId: tu.Id, isError: true).ConfigureAwait(false);
                    continue;
                }

                // Phase 87 Track D — for scope-aware tools (Artifact + Document*),
                // inject workspace_id, project_id, and run_id from the runtime if
                // the LLM omitted them. Without this the tool falls back to its
                // own default and an artifact can land outside the user's
                // personal workspace.
                var toolInput = await AugmentScopeIfNeededAsync(tu.Name, tu.Input, ct).ConfigureAwait(false);

                yield return new RuntimeEvent.ToolUseRequested(tu.Id, tu.Name, toolInput);

                LogToolDispatched(_logger, tu.Name);
                var toolSw = Stopwatch.StartNew();

                ToolExecutionResult execResult;
                try
                {
                    execResult = await RunInFlow(turnFlow, () => _toolExecutor.ExecuteAsync(tu.Name, toolInput, ct)).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!originalCt.IsCancellationRequested)
                {
                    timedOut = true;
                    break;
                }

                toolSw.Stop();
                LogToolResult(_logger, tu.Name, toolSw.ElapsedMilliseconds, execResult.IsError);

                // Step C: sanitize the tool output once before it reaches the UI, history,
                // session_entries, or hooks. PII in file content, web responses, and shell
                // output is replaced with deterministic placeholders here so it never
                // appears in storage or in subsequent LLM context.
                var toolOutput = _sanitizer?.SanitizeRawText(execResult.Output) ?? execResult.Output;

                yield return new RuntimeEvent.ToolResult(tu.Id, tu.Name, toolOutput, execResult.IsError);

                if (!execResult.Success && toolOutput.Contains("denied", StringComparison.OrdinalIgnoreCase))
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

                toolResultPairs.Add((new ToolResultContentBlock.TextBlock(toolOutput), execResult.IsError));

                await AppendSessionEntryAsync("tool_result", toolOutput, ct,
                    toolName: tu.Name, toolUseId: tu.Id, isError: execResult.IsError)
                    .ConfigureAwait(false);

                // Deterministic-failure detector: same tool + same input + error twice in a turn.
                // Covers infra bugs (NOT NULL constraint, etc.) the LLM cannot retry its way out of.
                if (execResult.IsError)
                {
                    var inputHash = tu.Input.ToString().GetHashCode(StringComparison.Ordinal);
                    var key = $"{tu.Name}|{inputHash:X8}";
                    repeatedErrorCalls.TryGetValue(key, out var failCount);
                    repeatedErrorCalls[key] = failCount + 1;

                    var isInternal = execResult.Output.StartsWith("[INTERNAL_ERROR]", StringComparison.Ordinal);
                    if (failCount + 1 >= 2 || isInternal && failCount + 1 >= 1)
                    {
                        LogInternalErrorRepeat(_logger, tu.Name, SessionId);
                        deterministicFailureDetected = true;
                        deterministicFailureTool = tu.Name;
                        deterministicFailureMessage = toolOutput;
                    }
                }
            }

            if (timedOut) break;

            if (deterministicFailureDetected)
            {
                var raw = deterministicFailureMessage ?? string.Empty;
                var summary = raw.Length > 400 ? raw[..399] + "…" : raw;
                yield return new RuntimeEvent.RuntimeError(
                    $"Aborted: tool '{deterministicFailureTool}' failed deterministically. {summary}");
                yield break;
            }

            // Append ONE tool-result InputContentBlock per tool call so the LLM receives correctly
            // paired tool_call_id → tool_result associations (OpenAI requires 1:1 pairing).
            var toolResultInputBlocks = new List<InputContentBlock>(toolUseBlocks.Count);
            for (var i = 0; i < toolUseBlocks.Count; i++)
            {
                toolResultInputBlocks.Add(new InputContentBlock.ToolResultBlock(
                    toolUseBlocks[i].Id,
                    [toolResultPairs[i].Content],
                    toolResultPairs[i].IsError));
            }
            _history.Add(new InputMessage("user", toolResultInputBlocks));

            round++;
        }

        if (timedOut)
        {
            turnSw.Stop();
            yield return new RuntimeEvent.RuntimeError(running.StoppedBySignOut ? Auth.RunningWork.StoppedMessage
                : deadline.RunLimitReached ? RunLimits.StoppedMessage(deadline.RunLimit)
                : $"Turn timed out after {turnTimeoutSeconds} seconds.");
            yield break;
        }

        turnSw.Stop();
        LogMaxRoundsReached(_logger, MaxToolRounds, SessionId);
        yield return new RuntimeEvent.RuntimeError($"Maximum tool rounds ({MaxToolRounds}) reached.");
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

    private static readonly int[] s_retryDelaysMs = [1000, 2000, 4000];

    /// <summary>
    /// Reads all SSE stream events from the provider, retrying on transient errors (up to 3 attempts).
    /// </summary>
    private async Task<(List<RuntimeEvent> Events, StreamAccumulation Accumulated)> CollectStreamEventsAsync(
        Sovrant.Api.Providers.ILlmProvider provider,
        MessagesRequest request,
        CancellationToken ct)
    {
        const int MaxAttempts = 3;

        (List<RuntimeEvent> Events, StreamAccumulation Accumulated) last = default;

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            last = await AttemptCollectAsync(provider, request, ct).ConfigureAwait(false);

            if (last.Accumulated.Success) return last;

            var errEvent = last.Events.OfType<RuntimeEvent.RuntimeError>().FirstOrDefault();
            if (errEvent is null || !IsRetryableError(errEvent.Message) || attempt == MaxAttempts)
                return last;

            var delayMs = s_retryDelaysMs[attempt - 1];
            LogRetry(_logger, attempt, MaxAttempts, errEvent.Message, delayMs);
            await Task.Delay(delayMs, ct).ConfigureAwait(false);
        }

        return last;
    }

    /// <summary>The model's reply had no content at all (no text, no tool calls, no output tokens).</summary>
    internal const string EmptyResponseError =
        "The model returned an empty response. This often happens when a free model is busy; please try again.";

    private static bool IsRetryableError(string message) =>
        message.Contains(EmptyResponseError, StringComparison.Ordinal) ||
        message.Contains("429", StringComparison.Ordinal) ||
        message.Contains("500", StringComparison.Ordinal) ||
        message.Contains("502", StringComparison.Ordinal) ||
        message.Contains("503", StringComparison.Ordinal) ||
        message.Contains("504", StringComparison.Ordinal) ||
        message.Contains("Provider returned error", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("too many requests", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Single attempt: reads all SSE stream events from the provider and accumulates them into structured result data.
    /// </summary>
    private async Task<(List<RuntimeEvent> Events, StreamAccumulation Accumulated)> AttemptCollectAsync(
        Sovrant.Api.Providers.ILlmProvider provider,
        MessagesRequest request,
        CancellationToken ct)
    {
        var events = new List<RuntimeEvent>();
        var textBuilders = new Dictionary<int, StringBuilder>();
        var toolUseBuilders = new Dictionary<int, (string Id, string Name, StringBuilder InputJson)>();
        var stopReason = "end_turn";
        var inputTokens = 0;
        var outputTokens = 0;
        var success = true;

        try
        {
            await foreach (var ev in provider.StreamAsync(request, ct).ConfigureAwait(false))
            {
                switch (ev)
                {
                    case StreamEvent.MessageStart { Message.Usage.InputTokens: var it }:
                        inputTokens = it;
                        break;

                    case StreamEvent.ContentBlockStart { Index: var idx, ContentBlock: OutputContentBlock.TextBlock }:
                        textBuilders[idx] = new StringBuilder();
                        break;

                    case StreamEvent.ContentBlockStart
                    {
                        Index: var idx,
                        ContentBlock: OutputContentBlock.ToolUseBlock tu
                    }:
                        toolUseBuilders[idx] = (tu.Id, tu.Name, new StringBuilder());
                        break;

                    case StreamEvent.ContentBlockDelta { Index: var idx, Delta: ContentBlockDelta.TextDelta td }:
                        if (textBuilders.TryGetValue(idx, out var tsb))
                            tsb.Append(td.Text);
                        events.Add(new RuntimeEvent.TextChunk(td.Text));
                        break;

                    case StreamEvent.ContentBlockDelta { Index: var idx, Delta: ContentBlockDelta.InputJsonDelta ij }:
                        if (toolUseBuilders.TryGetValue(idx, out var tbEntry))
                            tbEntry.InputJson.Append(ij.PartialJson);
                        break;

                    case StreamEvent.MessageDelta { Delta.StopReason: var sr, Usage.InputTokens: var it, Usage.OutputTokens: var ot }:
                        if (sr is not null) stopReason = sr;
                        if (it > 0) inputTokens = it;   // OpenAI sends input tokens here (not in MessageStart)
                        outputTokens = ot;
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidOperationException ex)
        {
            LogRequestFailed(_logger, ex.Message);
            success = false;
            events.Add(new RuntimeEvent.RuntimeError(
                FormatProviderError(ex.Message, provider.Name, request.Model)));
        }
        catch (HttpRequestException ex)
        {
            LogRequestFailed(_logger, ex.Message);
            success = false;
            events.Add(new RuntimeEvent.RuntimeError(
                FormatProviderError(ex.Message, provider.Name, request.Model)));
        }

        // Build the collected content blocks
        var blocks = new List<OutputContentBlock>();

        foreach (var (_, sb) in textBuilders.OrderBy(kv => kv.Key))
        {
            var text = sb.ToString();
            if (!string.IsNullOrEmpty(text))
                blocks.Add(new OutputContentBlock.TextBlock(text));
        }

        foreach (var (_, (id, name, inputJson)) in toolUseBuilders.OrderBy(kv => kv.Key))
        {
            var inputElement = ParseToolInput(inputJson.ToString());
            blocks.Add(new OutputContentBlock.ToolUseBlock(id, name, inputElement));
        }

        // A call that "succeeds" with no text, no tool calls and no output tokens is a failed
        // reply (seen with busy :free models), not an answer. Surface it as a retryable error
        // instead of ending the turn silently, which looked like the prompt was ignored.
        if (success && blocks.Count == 0 && outputTokens == 0)
        {
            success = false;
            LogRequestFailed(_logger, EmptyResponseError);
            events.Add(new RuntimeEvent.RuntimeError(FormatProviderError(EmptyResponseError, provider.Name, request.Model)));
        }

        var accumulated = new StreamAccumulation(success, stopReason, inputTokens, outputTokens, blocks);
        return (events, accumulated);
    }

    private static JsonElement ParseToolInput(string json)
    {
        // Use Clone() so the returned JsonElement owns its memory independently of the
        // JsonDocument (which is otherwise eligible for GC and ArrayPool reclamation).
        if (string.IsNullOrWhiteSpace(json))
            return JsonDocument.Parse("{}").RootElement.Clone();

        try
        {
            return JsonDocument.Parse(json).RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonDocument.Parse("{}").RootElement.Clone();
        }
    }

    private static List<InputContentBlock> ConvertToInputBlocks(List<OutputContentBlock> blocks)
    {
        var result = new List<InputContentBlock>(blocks.Count);
        foreach (var block in blocks)
        {
            switch (block)
            {
                case OutputContentBlock.TextBlock t:
                    result.Add(new InputContentBlock.TextBlock(t.Text));
                    break;
                case OutputContentBlock.ToolUseBlock tu:
                    result.Add(new InputContentBlock.ToolUseBlock(tu.Id, tu.Name, tu.Input));
                    break;
                // Thinking blocks are not sent back to the API as input
            }
        }

        return result;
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
    private async Task<RuntimeEvent.HistoryCompacted?> MaybeCompactHistoryAsync(int inputTokens, CancellationToken ct)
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
            var (_, accumulated) = await AttemptCollectAsync(provider, summaryRequest, ct).ConfigureAwait(false);

            var summaryText = string.Join(string.Empty,
                accumulated.Blocks.OfType<OutputContentBlock.TextBlock>().Select(b => b.Text)).Trim();

            if (!accumulated.Success || string.IsNullOrEmpty(summaryText)) return null;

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
    };

    /// <summary>
    /// Phase 87 Track D — for scope-aware tools, fills in workspace_id,
    /// project_id, and run_id when the LLM omitted them. Pure: returns a new
    /// <see cref="JsonElement"/> when augmentation is needed; otherwise
    /// returns the original.
    /// </summary>
    private async Task<JsonElement> AugmentScopeIfNeededAsync(string toolName, JsonElement input, CancellationToken ct)
    {
        if (!s_scopeAwareTools.Contains(toolName))
            return input;

        if (input.ValueKind != JsonValueKind.Object)
            return input;

        var hasWorkspace = input.TryGetProperty("workspace_id", out var wsProp) && wsProp.ValueKind == JsonValueKind.String;
        var hasProject = input.TryGetProperty("project_id", out var projProp) && projProp.ValueKind == JsonValueKind.String;
        var hasRun = input.TryGetProperty("run_id", out var runProp) && runProp.ValueKind == JsonValueKind.String;

        var resolvedUserId = _ownerUserId is { Length: > 0 } u ? u : WorkspaceIdentity.CurrentUserId;
        var defaultWorkspace = Environment.GetEnvironmentVariable("SOVRANT_WORKSPACE_ID")
            ?? WorkspaceIdentity.DefaultPersonalFor(resolvedUserId);
        var defaultProject = Environment.GetEnvironmentVariable("SOVRANT_PROJECT_ID")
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

        if (hasWorkspace && hasProject && hasRun && !overrideWorkspace)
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

            var finalWorkspace = (!hasWorkspace || overrideWorkspace) ? defaultWorkspace : wsProp.GetString()!;
            // A foreign workspace drags its project id with it, so reset the project too.
            var finalProject = (!hasProject || overrideWorkspace) ? defaultProject : projProp.GetString()!;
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

    private async Task AppendSessionEntryAsync(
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
    }

    private RuntimeEvent.TurnCost? RecordCostIfEnabled(int inputTokens, int outputTokens)
    {
        if (_costFacade is null) return null;
        var record = _costFacade.RecordTurn(
            _sessionId, Model, inputTokens, outputTokens);
        return new RuntimeEvent.TurnCost(record.EstimatedUsd, record.Source);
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

    private sealed record StreamAccumulation(
        bool Success,
        string StopReason,
        int InputTokens,
        int OutputTokens,
        List<OutputContentBlock> Blocks);
}
