using Sovrant.Rendering.Forms;
using Sovrant.Api.Ui;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Commands;
using Sovrant.Desktop.Adapters;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Conversation.Engines;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Knowledge;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Desktop.ViewModels;

/// <summary>Phase 140 — one card in the chat welcome's "What Sovrant can do" strip.</summary>
public sealed record CapabilityCard(string IconName, string Title, string Description, string Page);

public partial class ChatViewModel : ViewModelBase, IDisposable
{
    private readonly IRuntimeSessionPool _sessionPool;
    private readonly ISessionStore _sessionStore;
    private readonly IAuditStore _auditStore;
    private readonly IKnowledgeAttributionStore? _attributionStore;
    private readonly SlashCommandDispatcher _commandDispatcher;
    private readonly IWorkspaceService? _workspaceService;
    private readonly DesktopConfirmationHandler? _confirmationHandler;
    private readonly ActiveContextViewModel _activeContext;
    private readonly ActiveSessionsViewModel _activeSessions;
    private readonly SovrantConfig _config;

    // True while a turn for this session is owned by _activeSessions.
    private bool _isBackgroundSession;

    private string? _agentSystemPrompt;

    [ObservableProperty]
    private string? _agentName;

    [ObservableProperty]
    private string _sessionId;

    [ObservableProperty]
    private string _inputText = string.Empty;

    [ObservableProperty]
    private bool _isSending;

    [ObservableProperty]
    private int _tokenCount;

    [ObservableProperty]
    private decimal _sessionCost;

    [ObservableProperty]
    private bool _hasMessages;

    [ObservableProperty]
    private bool _showCommandSuggestions;

    // Phase 99 — defaults to private; reads stored state on session resume.
    [ObservableProperty]
    private bool _isSessionPrivate = true;

    // Remember panel state
    [ObservableProperty] private bool _isRememberOpen;
    [ObservableProperty] private string _rememberText = string.Empty;
    [ObservableProperty] private bool _rememberIsPrivate = true;
    [ObservableProperty] private string _rememberStatus = string.Empty;

    public ActiveContextViewModel ActiveContext => _activeContext;
    public ObservableCollection<MessageViewModel> Messages { get; } = [];
    public ObservableCollection<CommandSuggestion> CommandSuggestions { get; } = [];
    /// <summary>Active MCP servers are managed by <see cref="ActiveContextViewModel"/>, not per-chat.</summary>
    public IReadOnlyList<string> ActiveMcpServers => _activeContext.ActiveMcpServers;

    /// <summary>Raised after a turn completes (message sent and response received).</summary>
    public event Action? TurnCompleted;

    public ChatViewModel(IRuntimeSessionPool sessionPool, ISessionStore sessionStore,
        IAuditStore auditStore,
        SlashCommandDispatcher commandDispatcher, ActiveContextViewModel activeContext,
        ActiveSessionsViewModel activeSessions,
        SovrantConfig config,
        DesktopConfirmationHandler? confirmationHandler = null,
        IKnowledgeAttributionStore? attributionStore = null,
        IWorkspaceService? workspaceService = null,
        FormDrafts? formDrafts = null,
        Sovrant.Runtime.ChatFiles.IChatFiles? chatFiles = null,
        Sovrant.Runtime.Skills.ISkillService? skills = null,
        Sovrant.Runtime.Library.ILibraryService? library = null,
        Sovrant.Runtime.Skills.IBuiltInSkills? builtInSkills = null,
        Sovrant.Voice.VoiceInput? voice = null,
        Sovrant.Desktop.Voice.IMicrophone? microphone = null,
        Sovrant.Runtime.Auth.IPrincipalAccessor? principal = null)
    {
        // Connected to a server, the model is downloaded to this person's own computer.
        UseVoice(voice, microphone, App.IsConnectedToServer || principal?.IsAdmin == true);
        _chatFiles = chatFiles;
        Drafts = formDrafts ?? new();
        _sessionPool = sessionPool;
        _sessionStore = sessionStore;
        _auditStore = auditStore;
        _attributionStore = attributionStore;
        _commandDispatcher = commandDispatcher;
        _confirmationHandler = confirmationHandler;
        _activeContext = activeContext;
        _activeSessions = activeSessions;
        _config = config;
        _workspaceService = workspaceService;
        _sessionId = $"session-{Guid.NewGuid():N}";

        if (_confirmationHandler is not null)
            _confirmationHandler.ConfirmationRequested += OnConfirmationRequested;

        _activeContext.PropertyChanged += OnActiveContextPropertyChanged;
        _activeContext.ToolGroupsChosen += OnToolGroupsChosen;
        // The last chat's choices don't belong to this new one.
        _activeContext.ShowToolGroups(NoToolChoices);
        Folders = FolderListViewModel.ForChat(() => SessionId);
        Messages.CollectionChanged += OnMessagesChanged;
        if (skills is not null && library is not null && builtInSkills is not null && !App.IsConnectedToServer)
        {
            Skills = new ChatSkillsViewModel(skills, library, builtInSkills, () => SessionId, () => _activeContext.ActiveWorkspaceId);
            _ = Skills.ReloadAsync();
        }
    }

    /// <summary>The skills this chat carries; null while connected to a server.</summary>
    public ChatSkillsViewModel? Skills { get; }

    /// <summary>The folders on disk Sovrant may use in this chat.</summary>
    public FolderListViewModel? Folders { get; }

    public bool HasFolders => Folders is not null;

    /// <summary>
    /// While connected, the server picks the model and integrations and keeps the memory. This app's own would have no effect, so they aren't offered.
    /// </summary>
    public static bool IsServerInCharge => App.IsConnectedToServer;

    /// <summary>The opposite of <see cref="IsServerInCharge"/>, for the parts of the page only the embedded runtime uses.</summary>
    public static bool IsThisAppInCharge => !App.IsConnectedToServer;

    private void OnActiveContextPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ActiveContextViewModel.ActiveWorkspaceId) or nameof(ActiveContextViewModel.ActiveProjectId))
            _ = Skills?.ReloadAsync();

        if (e.PropertyName == nameof(ActiveContextViewModel.ActiveAgentName)
            && _activeContext.ActiveAgentName is null)
        {
            AgentName = null;
            _agentSystemPrompt = null;
        }
    }

    private void OnConfirmationRequested(ConfirmationRequest request)
    {
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            // Find the current assistant message and add the confirmation inline.
            var lastAssistant = Messages.LastOrDefault(m => m.Role == "assistant");
            lastAssistant?.AddConfirmation(request);
        });
    }

    public void SetAgentScope(string agentName, string? systemPrompt)
    {
        AgentName = agentName;
        _agentSystemPrompt = systemPrompt;
        _activeContext.ActiveAgentName = agentName;
    }

    public void SeedInput(string text)
    {
        InputText = text;
    }

    public async Task LoadSessionAsync(string sessionId, CancellationToken ct = default)
    {
        _projectFilingDone = true; // an existing conversation keeps the project it already has
        SessionId = sessionId;
        Messages.Clear();

        // Stays on the UI thread: the messages below are bound to the page, and a server really answers from another thread.
        var storedPrivacy = await _sessionStore.GetIsPrivateAsync(sessionId, ct);
        IsSessionPrivate = storedPrivacy ?? true;

        var storedAgent = await _sessionStore.GetAgentNameAsync(sessionId, ct);
        AgentName = storedAgent;
        _activeContext.ActiveAgentName = storedAgent;

        _activeContext.ShowToolGroups(Sovrant.Runtime.Tools.ToolGroupState.Parse(await _sessionStore.GetToolGroupsAsync(sessionId, ct)).Modes);

        var entries = await _sessionStore.LoadAsync(sessionId, ownerUserId: App.SovrantUserId, ct: ct);
        var engine = AgentEngines.NameOf(await _sessionStore.GetEngineAsync(sessionId, ct));
        var compactedPending = false;
        foreach (var entry in entries)
        {
            // Phase 148: note the reply during which older messages were summarised.
            if (entry.Role == Sovrant.Runtime.Conversation.ConversationCompaction.EntryRole)
            {
                compactedPending = true;
                continue;
            }
            if (entry.Role is "user" or "assistant")
            {
                Messages.Add(new MessageViewModel
                {
                    Role = entry.Role,
                    Text = entry.Content,
                    IsComplete = true,
                    ModelName = entry.Role == "assistant" ? entry.Model : null,
                    ProviderName = entry.Role == "assistant" ? entry.Provider : null,
                    EngineName = entry.Role == "assistant" ? engine : null,
                    UserDisplayName = entry.Role == "user" ? _activeContext.UserDisplayName : null,
                    HistoryCompacted = compactedPending && entry.Role == "assistant",
                });
                if (entry.Role == "assistant") compactedPending = false;
            }
        }
        if (compactedPending && Messages.LastOrDefault(m => !m.IsUser) is { } lastReply)
            lastReply.HistoryCompacted = true;

        HasMessages = Messages.Count > 0;

        // A new version that was started and never written (the app closed in between): bring the earlier one back.
        if (!_activeSessions.IsRunning(sessionId)
            && (await _sessionStore.GetVersionsAsync(sessionId, App.SovrantUserId, ct)).UnfinishedEntryId is { } unfinished
            && await VersionActions.ShowAsync(_sessionStore, _sessionPool, sessionId, unfinished, App.SovrantUserId, ct))
        {
            await LoadSessionAsync(sessionId, ct);
            return;
        }

        await RefreshVersionsAsync(sessionId, entries, ct);
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync(CancellationToken ct)
    {
        var text = InputText.Trim();
        if (string.IsNullOrEmpty(text) || Uploading) return;

        InputText = string.Empty;

        // Try slash command dispatch first.
        // A team skill's command goes to the agent as written.
        if (text.StartsWith('/', StringComparison.Ordinal) && Skills?.HasCommand(text) != true)
        {
            await HandleSlashCommandAsync(text, ct);
            return;
        }

        var files = TakeReadyFiles();
        var again = _filesAgain;
        _filesAgain = [];
        await SendToRuntimeAsync(text, ct, files: [.. again, .. files]);
    }

    /// <summary><em>Ask for a fix</em> on a diagram that couldn't be drawn. What is typed in the message box stays there.</summary>
    [RelayCommand]
    private async Task AskForDiagramFixAsync(string? request, CancellationToken ct)
    {
        if (!IsSending && !string.IsNullOrWhiteSpace(request))
            await SendToRuntimeAsync(request, ct);
    }

    private async Task HandleSlashCommandAsync(string text, CancellationToken ct)
    {
        HasMessages = true;
        await Dispatcher.UIThread.InvokeAsync(() =>
            Messages.Add(new MessageViewModel { Role = "user", Text = text, UserDisplayName = _activeContext.UserDisplayName }));

        try
        {
            await App.RuntimeReady.Task.WaitAsync(ct).ConfigureAwait(false);

            var result = await _commandDispatcher.TryDispatchAsync(text, App.SovrantUserId, ct).ConfigureAwait(false);

            if (result is null)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                    Messages.Add(new MessageViewModel { Role = "assistant", Text = "Unknown command. Type /help for a list.", IsComplete = true }));
                return;
            }

            // Handle special actions
            if (result.ShouldClearHistory)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Messages.Clear();
                    HasMessages = false;
                    TokenCount = 0;
                    SessionCost = 0;
                    SessionId = $"session-{Guid.NewGuid():N}";
                    _activeContext.ShowToolGroups(NoToolChoices);
                    _projectFilingDone = false;
                });
                return;
            }

            // If the command wants to inject as a user message, send it to the LLM
            if (result.InjectAsUserMessage is not null)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                    Messages.Add(new MessageViewModel { Role = "assistant", Text = "Running command...", IsComplete = true }));
                await SendToRuntimeAsync(result.InjectAsUserMessage, ct);
                return;
            }

            // Show command output
            if (!string.IsNullOrEmpty(result.Output))
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                    Messages.Add(new MessageViewModel { Role = "assistant", Text = result.Output, IsComplete = true }));
            }

            if (result.ShouldExit)
            {
                // Desktop: close the app
                await Dispatcher.UIThread.InvokeAsync(() => App.MainWindow?.Close());
            }
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
                Messages.Add(new MessageViewModel { Role = "assistant", Text = $"Command error: {ex.Message}", IsComplete = true }));
        }
    }

    private async Task SendToRuntimeAsync(
        string text, CancellationToken ct, ModelPick? model = null, bool newVersion = false,
        IReadOnlyList<Sovrant.Runtime.ChatFiles.ChatFile>? files = null)
    {
        const int maxActive = 5;
        if (_activeSessions.RunningCount() >= maxActive)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
                Messages.Add(new MessageViewModel
                {
                    Role = "assistant",
                    Text = $"Cannot start: you already have {maxActive} background session(s) running. Wait for one to finish or cancel it.",
                    IsComplete = true,
                }));
            return;
        }

        var isFirstMessage = !newVersion && Messages.All(m => m.Role != "user");
        if (isFirstMessage && AgentName is not null)
        {
            try
            {
                await _sessionStore.SetAgentNameAsync(SessionId, AgentName, ownerUserId: App.SovrantUserId, ct: CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    InputText = text;
                    HasMessages = true;
                    Messages.Add(new MessageViewModel { Role = "assistant", Text = $"Couldn't start a chat with {AgentName}: {ex.Message}", IsComplete = true });
                });
                return;
            }
        }
        // Phase 116 H — turn index = number of assistant messages already in the list.
        var turnIndex = Messages.Count(m => !m.IsUser);
        var assistantMsg = new MessageViewModel { Role = "assistant", ModelName = model?.Model ?? _config.Model, TurnIndex = turnIndex };

        IReadOnlyList<string> fileIds = [];
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (Messages.Count == 0 || Messages[^1].Role != "user" || Messages[^1].Text != text)
                Messages.Add(new MessageViewModel { Role = "user", Text = text, UserDisplayName = _activeContext.UserDisplayName });
            if (files is { Count: > 0 })
                Messages[^1].Files = files;
            fileIds = [.. Messages[^1].Files.Select(f => f.Id)];
            assistantMsg.StartThinking(text);
            Messages.Add(assistantMsg);
            IsSending = true;
            HasMessages = true;
        });

        string? title = null;
        if (isFirstMessage)
        {
            title = text.Length > 60 ? text[..60] + "..." : text;
            await _sessionStore.SetTitleAsync(SessionId, title, ownerUserId: App.SovrantUserId, ct: CancellationToken.None)
                .ConfigureAwait(false);
            // File it in the selected project before the sidebar refreshes, so the chat never shows up under "No project" first.
            await FileInSelectedProjectAsync().ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() => TurnCompleted?.Invoke());
        }

#pragma warning disable CA2000 // ownership transferred to ActiveSessionsViewModel
        var bgCts = new CancellationTokenSource();
#pragma warning restore CA2000
        _isBackgroundSession = true;
        _activeSessions.BeginTurn(SessionId, title, bgCts);
        _activeSessions.Attach(SessionId, evt =>
            Dispatcher.UIThread.Post(() => HandleEvent((RuntimeEvent)evt, assistantMsg)));

        _ = Task.Run(async () => await RunTurnAsync(text, fileIds, assistantMsg, bgCts, model), CancellationToken.None);
    }

    /// <summary>
    /// Phase 158: the person's own max tokens and "Check what you ask for". Web search is not set here: this app has one person, so it
    /// lives in the shared configuration, where <c>/websearch</c> can still change it for now.
    /// </summary>
    private async Task ApplyChatDefaultsAsync(SessionConfig session, CancellationToken ct)
    {
        if (App.IsConnectedToServer || App.Services?.GetService(typeof(Sovrant.Runtime.Preferences.IUserPreferenceStore))
                is not Sovrant.Runtime.Preferences.IUserPreferenceStore prefs) return;
        var defaults = await Sovrant.Runtime.Preferences.ChatDefaults.LoadAsync(App.SovrantUserId, prefs,
            App.Services.GetService(typeof(IWorkspaceSettingsStore)) as IWorkspaceSettingsStore, ct: ct,
            workspaceId: _activeContext.ActiveWorkspaceId).ConfigureAwait(false);
        session.MaxTokens = defaults.MaxTokens;
        session.IntentCheck = defaults.IntentCheck;
        session.ReplyCharts = defaults.Charts;
        session.FollowFolderInstructions = defaults.FollowInstructions;
        session.CheckCodeChanges = defaults.CheckCode;
        session.ReplyViews = await ReadViewModeAsync(ct).ConfigureAwait(false);
        session.WebSearch = defaults.WebSearchSetByAdmin ? defaults.WebSearch : null;
    }

    private async Task RunTurnAsync(string text, IReadOnlyList<string> fileIds, MessageViewModel assistantMsg, CancellationTokenSource turn, ModelPick? model = null)
    {
        var token = turn.Token;
        var sessionId = SessionId; // "New chat" can change it while this runs
        _sessionPool.BeginTurn(sessionId, App.SovrantUserId);
        try
        {
            await App.RuntimeReady.Task.WaitAsync(token).ConfigureAwait(false);

            var pooled = await _sessionPool.GetOrCreateAsync(sessionId,
                agentSystemPrompt: _agentSystemPrompt,
                agentName: AgentName,
                ct: token).ConfigureAwait(false);

            // Sync privacy — session row may have just been created with default
            // is_private = true; persist any pre-message toggle the user made.
            if (!IsSessionPrivate)
                await _sessionStore.UpdatePrivacyAsync(sessionId, App.SovrantUserId, false, token).ConfigureAwait(false);

            // Apply the session-level MCP selection from ActiveContextViewModel (opt-in).
            var activeMcps = _activeContext.ActiveMcpServers;
            // Nothing ticked means no integration tools: null would mean every connected server.
            pooled.Config.AllowedMcpServers = activeMcps;
            await _sessionStore.SetMcpConnectionsAsync(sessionId, pooled.Config.AllowedMcpServers, ownerUserId: App.SovrantUserId, ct: token)
                .ConfigureAwait(false);

            // The person's Auto, On or Off choices for this chat.
            pooled.Config.ToolGroups = _activeContext.ToolGroupModes;

            // Which workspace's Library a chat that isn't saved yet reads from.
            pooled.Config.WorkspaceId = _activeContext.ActiveWorkspaceId;

            await ApplyChatDefaultsAsync(pooled.Config, token).ConfigureAwait(false);

            // "Try with another model" is for this one reply.
            var ownModel = pooled.Config.Model;
            if (model is not null)
                pooled.Config.Model = model.Model;

            try
            {
                using var _scope = SessionContext.Push(pooled.Config);
                using var _attached = Sovrant.Runtime.ChatFiles.TurnFiles.Begin(fileIds);
                await foreach (var ev in pooled.Runtime.RunTurnAsync(text, token))
                {
                    _activeSessions.PushEvent(sessionId, ev, turn);
                }
            }
            finally
            {
                if (model is not null)
                    pooled.Config.Model = ownModel;
            }

            _activeSessions.Complete(sessionId, turn);
        }
        catch (OperationCanceledException)
        {
            _activeSessions.Fail(sessionId, "Cancelled", turn);
        }
        catch (Exception ex)
        {
            _activeSessions.Fail(sessionId, ex.Message, turn);
        }
        finally
        {
            _sessionPool.EndTurn(sessionId, App.SovrantUserId);
            await FileInSelectedProjectAsync().ConfigureAwait(false);

            // Phase 116 H — load attributions off the UI thread before the UI update.
            List<KnowledgeAttribution>? sources = null;
#pragma warning disable CA1031
            try
            {
                if (_attributionStore is not null)
                {
                    var all = await _attributionStore.GetBySessionAsync(sessionId, CancellationToken.None);
                    sources = all.Where(a => a.TurnIndex == assistantMsg.TurnIndex).ToList();
                }
            }
            catch { /* best-effort */ }
#pragma warning restore CA1031

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                // After Stop the next reply may be running already: leave its Stop button alone.
                if (!_activeSessions.IsRunning(SessionId))
                    IsSending = false;
                assistantMsg.CompleteStreaming(cutOff: true);
                if (sources is not null)
                {
                    foreach (var a in sources) assistantMsg.Sources.Add(a);
                    if (sources.Count > 0) assistantMsg.HasSources = true;
                }
                TurnCompleted?.Invoke();
            });
            // The message just sent is saved now: it can be edited, and may have a second version.
            await Dispatcher.UIThread.InvokeAsync(() => RefreshVersionsAsync(sessionId));
        }
    }

    /// <summary>
    /// Called by MainViewModel when the user navigates back to a parked background chat.
    /// Replays buffered events and re-subscribes to live events.
    /// </summary>
    public async Task ReAttachToBackground()
    {
        if (!_activeSessions.HasSession(SessionId))
        {
            // Session completed while parked in background — reload from store so the
            // full turn history (including any messages written during background run) is shown.
            await LoadSessionAsync(SessionId);
            return;
        }

        var lastAssistant = Messages.LastOrDefault(m => m.Role == "assistant");
        if (lastAssistant is null) return;

        // This chat stayed attached while it was parked (it's the same view model), so it already
        // has every event: re-attach for what comes next, but don't replay the buffer onto it — that
        // added the start of the reply a second time.
        var (_, isRunning) = _activeSessions.Attach(SessionId, evt =>
            Dispatcher.UIThread.Post(() => HandleEvent((RuntimeEvent)evt, lastAssistant)));

        IsSending = isRunning;
        _isBackgroundSession = isRunning;
    }

    [RelayCommand]
    private void Stop()
    {
        IsSending = false;

        if (_activeSessions.HasSession(SessionId))
        {
            _activeSessions.Cancel(SessionId);
        }
        _isBackgroundSession = false;
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelVoice();
            _voiceWriting?.Dispose();
            if (_isBackgroundSession && _activeSessions.HasSession(SessionId))
                _activeSessions.Detach(SessionId);

            if (_confirmationHandler is not null)
                _confirmationHandler.ConfirmationRequested -= OnConfirmationRequested;

            _activeContext.PropertyChanged -= OnActiveContextPropertyChanged;
            _activeContext.ToolGroupsChosen -= OnToolGroupsChosen;
            Folders?.Dispose();
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Phase 164: the chat's engine could not start. The person moves this chat to Sovrant's own and sends again.</summary>
    [RelayCommand]
    private async Task UseOwnEngineAsync(CancellationToken ct)
    {
        try
        {
            await _sessionStore.SetEngineAsync(SessionId, AgentEngines.Sovrant, App.SovrantUserId, ct);
        }
        catch (Exception ex)
        {
            Messages.LastOrDefault()?.SetError($"Couldn't change the engine of this chat: {ex.Message}");
            return;
        }
        await RetryLastAsync(ct);
    }

    [RelayCommand]
    private async Task RetryLastAsync(CancellationToken ct)
    {
        // Find the last user message and remove the failed assistant response.
        string? lastUserText = null;
        IReadOnlyList<Sovrant.Runtime.ChatFiles.ChatFile> lastFiles = [];
        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            if (Messages[i].Role == "assistant")
            {
                Messages.RemoveAt(i);
                continue;
            }
            if (Messages[i].Role == "user")
            {
                lastUserText = Messages[i].Text;
                lastFiles = Messages[i].Files;
                Messages.RemoveAt(i);
                break;
            }
        }

        if (lastUserText is null) return;

        // Re-send by setting InputText and invoking Send.
        InputText = lastUserText;
        _filesAgain = lastFiles;
        if (SendCommand.CanExecute(null))
            await SendAsync(ct);
    }

    [RelayCommand]
    private void ClearChat()
    {
        Messages.Clear();
        HasMessages = false;
        TokenCount = 0;
        SessionId = $"session-{Guid.NewGuid():N}";
        _activeContext.ShowToolGroups(NoToolChoices);
        _projectFilingDone = false;
    }

    // Phase 149 - a new conversation is filed in the project the sidebar has selected, once, after its first turn.
    private bool _projectFilingDone;

    /// <summary>
    /// Files a brand-new conversation in the selected project (and in the selected folder of it, as runs are). New conversations are Private, so this never widens who can
    /// read it; if the project can't be used (hidden, made private, or the storage provider has no projects yet) the chat
    /// simply stays in "No project".
    /// </summary>
    private async Task FileInSelectedProjectAsync()
    {
        if (_projectFilingDone) return;
        _projectFilingDone = true;
        var scope = _activeContext.Scope;
        if (scope.Kind != Sovrant.Runtime.Session.SidebarScopeKind.Project || scope.ProjectId is not { } projectId) return;
        try
        {
            if (App.Services?.GetService(typeof(Sovrant.Runtime.Projects.IProjectConversationMover)) is Sovrant.Runtime.Projects.IProjectConversationMover mover)
            {
                try
                {
                    await mover.MoveAsync(App.SovrantUserId, SessionId, projectId, _activeContext.ActiveFolderId).ConfigureAwait(false);
                }
                catch (Sovrant.Runtime.Session.SessionFolderException) when (_activeContext.ActiveFolderId is not null)
                {
                    // the folder was deleted or belongs to another project: file it at the project's top level instead
                    await mover.MoveAsync(App.SovrantUserId, SessionId, projectId, null).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is Sovrant.Runtime.Projects.ProjectException or Sovrant.Runtime.Session.SessionFolderException or NotSupportedException)
        {
            // stays in "No project"
        }
    }

    /// <summary>Raised with a page name when a capability card or "See everything on Home" is clicked.</summary>
    public event Action<string>? AreaRequested;

    /// <summary>
    /// Phase 140 — the chat welcome's capability strip. Integrations and Trust Boundary are admin-only,
    /// so members get Projects and the Privacy card (which opens Home) instead.
    /// </summary>
    public IReadOnlyList<CapabilityCard> Capabilities { get; private set; } = BuildCapabilities(isAdmin: false);

    /// <summary>Phase 159 - the starter cards this person can use (hidden while <see cref="StarterPrompts.Enabled"/> is off).</summary>
    public IReadOnlyList<StarterPrompt> Starters { get; private set; } = [];

    public void SetAdmin(bool isAdmin, bool swarmEnabled = false)
    {
        Capabilities = BuildCapabilities(isAdmin);
        OnPropertyChanged(nameof(Capabilities));
        Starters = StarterPrompts.For(isAdmin, swarmEnabled);
        OnPropertyChanged(nameof(Starters));
        _ = RefreshProjectIntroAsync();
    }

    // Phase 149 - first-project explainer on the empty chat: shown to someone with no projects who hasn't skipped it.
    [ObservableProperty]
    private bool _showProjectIntro;

    private async Task RefreshProjectIntroAsync()
    {
        try
        {
            var wsId = _activeContext.ActiveWorkspaceId;
            if (string.IsNullOrEmpty(wsId) || App.Services is null) { ShowProjectIntro = false; return; }
            var prefs = App.Services.GetService(typeof(Sovrant.Runtime.Preferences.IUserPreferenceStore)) as Sovrant.Runtime.Preferences.IUserPreferenceStore;
            if (prefs is not null && await prefs.GetAsync(App.SovrantUserId, Sovrant.Runtime.Preferences.UserPreferenceKeys.ProjectIntroDismissed).ConfigureAwait(false) == "true")
            {
                await Dispatcher.UIThread.InvokeAsync(() => ShowProjectIntro = false);
                return;
            }
            var projects = App.Services.GetService(typeof(Sovrant.Runtime.Projects.IProjectService)) as Sovrant.Runtime.Projects.IProjectService;
            var count = projects is null ? 1 : (await projects.ListVisibleAsync(wsId, App.SovrantUserId).ConfigureAwait(false)).Count;
            await Dispatcher.UIThread.InvokeAsync(() => ShowProjectIntro = count == 0);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => ShowProjectIntro = false);
        }
    }

    [RelayCommand]
    private static void CreateFirstProject()
    {
        if (App.Services?.GetService(typeof(SidebarViewModel)) is SidebarViewModel sidebar)
            sidebar.NewProjectCommand.Execute(null);
    }

    [RelayCommand]
    private async Task DismissProjectIntroAsync()
    {
        ShowProjectIntro = false;
        try
        {
            if (App.Services?.GetService(typeof(Sovrant.Runtime.Preferences.IUserPreferenceStore)) is Sovrant.Runtime.Preferences.IUserPreferenceStore prefs)
                await prefs.SetAsync(App.SovrantUserId, Sovrant.Runtime.Preferences.UserPreferenceKeys.ProjectIntroDismissed, "true").ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* shows again next time */ }
    }

    public static IReadOnlyList<CapabilityCard> BuildCapabilities(bool isAdmin)
    {
        List<CapabilityCard> cards =
        [
            new(IconNames.Agents, "Agents", "Your own assistants", "Agents"),
            new(IconNames.Team, "Teams & Swarms", "Agents working together", "Orchestration"),
            new(IconNames.Workflow, "Workflows", "Planned, scheduled work", "Workflows"),
            new(IconNames.Knowledge, "Knowledge", "Library, skills, memory", "Library"),
        ];
        if (isAdmin)
        {
            cards.Add(new(IconNames.Integrations, "Integrations", "MCP tools and platforms", "AdminPlatformIntegrations"));
            cards.Add(new(IconNames.Trust, "Trust Boundary", "Redaction and controls", "TrustBoundary"));
        }
        else
        {
            cards.Add(new(IconNames.Projects, "Projects", "Files and chats together", "Projects"));
            cards.Add(new(IconNames.Private, "Privacy", "You choose what teammates see", "Dashboard"));
        }
        return cards;
    }

    [RelayCommand]
    private void OpenArea(string? page)
    {
        if (!string.IsNullOrEmpty(page)) AreaRequested?.Invoke(page);
    }

    [RelayCommand]
    private void StartFrom(StarterPrompt starter)
    {
        if (starter.DesktopPage is { } page)
        {
            OpenArea(page);
            return;
        }
        InputText = starter.Text;
        if (SendCommand.CanExecute(null))
            SendCommand.Execute(null);
    }

    [RelayCommand]
    private async Task TogglePrivacyAsync(CancellationToken ct)
    {
        var newValue = !IsSessionPrivate;
        IsSessionPrivate = newValue;
        try
        {
            await _sessionStore.UpdatePrivacyAsync(SessionId, App.SovrantUserId, newValue, ct).ConfigureAwait(false);
            await _auditStore.LogPrivacyChangeAsync(App.SovrantUserId, "session", SessionId, newValue, ct).ConfigureAwait(false);
        }
        catch
        {
            IsSessionPrivate = !newValue;
            throw;
        }
    }

    [RelayCommand]
    private void ToggleRemember()
    {
        IsRememberOpen = !IsRememberOpen;
        RememberStatus = string.Empty;
    }

    [RelayCommand]
    private async Task SaveRememberAsync()
    {
        if (string.IsNullOrWhiteSpace(RememberText) || _workspaceService is null) return;
        try
        {
            var ws = await _workspaceService.GetPersonalAsync(App.SovrantUserId ?? string.Empty).ConfigureAwait(false);
            if (ws is null) { RememberStatus = "No workspace found."; return; }
            var now = DateTimeOffset.UtcNow;
            await _workspaceService.SaveMemoryAsync(new WorkspaceMemoryEntry
            {
                MemoryId = Guid.NewGuid().ToString("N"),
                WorkspaceId = ws.WorkspaceId,
                Layer = "note",
                Content = RememberText.Trim(),
                OwnerUserId = App.SovrantUserId ?? string.Empty,
                IsPrivate = RememberIsPrivate,
                CreatedAt = now,
                UpdatedAt = now,
            }).ConfigureAwait(false);
            RememberText = string.Empty;
            IsRememberOpen = false;
            RememberStatus = string.Empty;
        }
        catch (Exception ex)
        {
            RememberStatus = $"Failed: {ex.Message}";
        }
    }

    private bool CanSend() => !IsSending && !IsVoiceActive && !Uploading && !string.IsNullOrWhiteSpace(InputText);

    partial void OnInputTextChanged(string value)
    {
        SendCommand.NotifyCanExecuteChanged();
        UpdateCommandSuggestions(value);
    }

    partial void OnIsSendingChanged(bool value)
    {
        SendCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(InputWatermark));
        LinkForms();
    }

    /// <summary>Phase 137 — the composer placeholder; says a reply is generating while sending.</summary>
    public string InputWatermark => IsSending ? "Generating a reply…" : "Type a message or / for commands...";

    [RelayCommand]
    private void AcceptSuggestion(CommandSuggestion suggestion)
    {
        InputText = $"/{suggestion.Name} ";
        ShowCommandSuggestions = false;
    }

    private void UpdateCommandSuggestions(string input)
    {
        CommandSuggestions.Clear();

        if (!input.StartsWith('/', StringComparison.Ordinal) || input.Contains(' ', StringComparison.Ordinal))
        {
            ShowCommandSuggestions = false;
            return;
        }

        var query = input[1..];
        var matches = _commandDispatcher.Commands
            .Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(8);

        foreach (var cmd in matches)
            CommandSuggestions.Add(new CommandSuggestion(cmd.Name, cmd.Description));

        ShowCommandSuggestions = CommandSuggestions.Count > 0;
    }

    private void HandleEvent(RuntimeEvent ev, MessageViewModel msg)
    {
        switch (ev)
        {
            case RuntimeEvent.ModelSelected { Model: var model, ProviderName: var prov, Engine: var engine }:
                msg.ModelName = model;
                msg.ProviderName = prov;
                msg.EngineName = engine;
                break;

            case RuntimeEvent.EngineUnavailable:
                msg.StopThinking();
                msg.EngineFailed = true;
                break;

            case RuntimeEvent.TextChunk { Text: var chunk }:
                msg.AppendText(chunk);
                break;

            case RuntimeEvent.ToolUseRequested t:
                msg.AddToolUse(t.ToolName, t.ToolUseId);
                break;

            case RuntimeEvent.ToolResult t:
                msg.UpdateToolResult(t.ToolUseId, t.Content, t.IsError);
                break;

            case RuntimeEvent.ViewOffered { View: var view }:
                OfferView(view, msg);
                break;

            case RuntimeEvent.TurnComplete t:
                TokenCount += t.InputTokens + t.OutputTokens;
                msg.ModelName = t.Model;
                msg.ProviderName = t.ProviderName;
                msg.CompleteStreaming();
                IsSending = false; // hide stop button as soon as LLM is done; trailing events may still drain
                break;

            case RuntimeEvent.TurnCost { EstimatedUsd: var usd }:
                if (usd is not null)
                    SessionCost += usd.Value;
                break;

            case RuntimeEvent.RuntimeError { Message: var errMsg }:
                if (!msg.IsComplete) msg.SetError(errMsg);
                break;

            case RuntimeEvent.PermissionDenied { ToolName: var tool, Reason: var reason }:
                msg.AppendText($"\n\n*Permission denied for {tool}: {reason}*\n\n");
                break;

            case RuntimeEvent.ArtifactWritten a:
            {
                var ext = System.IO.Path.GetExtension(a.Path).TrimStart('.');
                var urlStr = a.AccessUrl?.ToString();
                var vm = new DocumentArtifactViewModel
                {
                    DisplayName = System.IO.Path.GetFileName(a.Path),
                    Format = (string.IsNullOrEmpty(a.Format) ? ext : a.Format).ToUpperInvariant(),
                    SizeText = DocumentArtifactParser.FormatSize(a.SizeBytes),
                    Icon = DocumentArtifactParser.FormatIconPublic(a.Format),
                    AccessUrl = urlStr,
                    LocalPath = a.AccessUrl is { IsFile: true } fu ? fu.LocalPath : null,
                };
                msg.AddStandaloneArtifact(vm);
                break;
            }

            // ── Phase 59 events ─────────────────────────────────────────
            case RuntimeEvent.IntentNarrated { Narration: var narration }:
                msg.IntentNarration = narration;
                msg.ThinkingText = narration;
                break;

            case RuntimeEvent.HistoryCompacted:
                msg.HistoryCompacted = true;
                break;

            case RuntimeEvent.CodeChecks checks:
                msg.Checks = checks;
                break;

            case RuntimeEvent.InstructionsFollowed instructions:
                msg.Instructions = instructions;
                break;

            case RuntimeEvent.ToolGroupNeeded needed:
                msg.ToolGroupNeededId = needed.GroupId;
                msg.ToolGroupNeededName = needed.GroupName;
                break;

            case RuntimeEvent.ReplyLimitReached { Limit: var limit }:
                msg.LimitReached = limit;
                break;

            case RuntimeEvent.ClarificationNeeded { Question: var question }:
                msg.ClarificationQuestion = question;
                msg.AppendText($"\n\n**Clarification needed:** {question}");
                break;

            case RuntimeEvent.PlanUpdated { Steps: var steps }:
                msg.Plan = steps;
                break;
        }
    }
}

public sealed record CommandSuggestion(string Name, string Description)
{
    public string Display => $"/{Name}";
}
