using Sovrant.Runtime.Checks;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Folders;
using Sovrant.Api.Ui;
using Sovrant.Desktop.Adapters;
using Sovrant.Rendering;
using Sovrant.Runtime.Knowledge;

namespace Sovrant.Desktop.ViewModels;

public partial class MessageViewModel : ViewModelBase
{
    private static readonly string[] ThinkingPhrases =
    [
        "Thinking...",
        "Reasoning through it...",
        "Gathering thoughts...",
        "Connecting the dots...",
        "Weighing the options...",
        "Working on it...",
    ];

    private DispatcherTimer? _elapsedTimer;
    private readonly Stopwatch _stopwatch = new();

    /// <summary>The files sent with the message (Phase 146 step 2).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFiles))]
    private IReadOnlyList<Sovrant.Runtime.ChatFiles.ChatFile> _files = [];

    public bool HasFiles => Files.Count > 0;

    [ObservableProperty]
    private string _role = "user";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownText))]
    private string _text = string.Empty;

    [ObservableProperty]
    private bool _isUser = true;

    [ObservableProperty]
    private bool _isThinking;

    [ObservableProperty]
    private string _thinkingText = "Thinking really hard...";

    /// <summary>True while text is still streaming in. Raw text is shown instead of markdown.</summary>
    [ObservableProperty]
    private bool _isStreaming;

    /// <summary>True when streaming is done and markdown should be rendered.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMetaLine), nameof(PlanCard))]
    private bool _isComplete;

    /// <summary>Elapsed time string shown while thinking/streaming (e.g. "3s", "1m 12s").</summary>
    [ObservableProperty]
    private string _elapsedText = string.Empty;

    /// <summary>True when the response ended in an error (shows error UI with retry).</summary>
    [ObservableProperty]
    private bool _hasError;

    /// <summary>User-friendly error message.</summary>
    [ObservableProperty]
    private string _errorMessage = string.Empty;

    /// <summary>The reply ended before the model was done with it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownText))]
    private bool _isCutOff;

    /// <summary>The text to draw: a reply that was cut off can end in the middle of a mark.</summary>
    public string ShownText => IsCutOff ? UnfinishedMarkdown.Tidy(Text) : Text;

    [ObservableProperty]
    private string _errorTitle = string.Empty;

    // ── Phase 59 properties ─────────────────────────────────────────────

    /// <summary>Phase 59d — what the system thinks the user wants, e.g. "I'll create a PDF report for you".</summary>
    [ObservableProperty]
    private string? _intentNarration;

    /// <summary>Phase 148 — older messages were summarised during this reply to fit the model's context window.</summary>
    [ObservableProperty]
    private bool _historyCompacted;

    /// <summary>Phase 148 — the note shown when <see cref="HistoryCompacted"/> is set.</summary>
    public static string HistoryCompactedNote => Sovrant.Runtime.Conversation.ConversationCompaction.ChatNote;

    /// <summary>Phase 59d — summary of what was actually done, derived from tool uses after completion.</summary>
    [ObservableProperty]
    private string? _actionSummary;

    /// <summary>Phase 59a — clarification question from the intent gate.</summary>
    [ObservableProperty]
    private string? _clarificationQuestion;

    /// <summary>Phase 152 — the plan this reply works through, or empty when it has none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlanCard))]
    private IReadOnlyList<Sovrant.Runtime.Conversation.PlanStep> _plan = [];

    /// <summary>The card for <see cref="Plan"/>.</summary>
    public PlanCardViewModel? PlanCard => Plan.Count > 0 ? new(Plan, live: !IsComplete) : null;

    /// <summary>Phase 59e — whether tools are actively executing (shows status bar).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRunningTools))]
    private bool _isExecutingTools;

    /// <summary>Whether to show the status bar: not while a plan waits, because then nothing runs.</summary>
    public bool ShowRunningTools => IsExecutingTools && !ToolUses.Any(t => t.IsPendingPlan);

    /// <summary>Status text shown during tool execution (e.g. "Running Read...").</summary>
    [ObservableProperty]
    private string _executionStatusText = string.Empty;

    /// <summary>The model that generated this response (e.g. "deepseek/deepseek-chat:free").</summary>
    [ObservableProperty]
    private string? _modelName;

    /// <summary>Phase 164: the engine that made this reply, or null for Sovrant's own, which is not named.</summary>
    [ObservableProperty]
    private string? _engineName;

    /// <summary>Phase 164: the chat's engine could not start, so the message was not sent.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMetaLine))]
    private bool _engineFailed;

    /// <summary>The line under a reply. A message that was never sent has none.</summary>
    public bool HasMetaLine => IsComplete && !EngineFailed;

    /// <summary>The provider that served this response (e.g. "OpenRouter").</summary>
    [ObservableProperty]
    private string? _providerName;

    /// <summary>Display name of the user who sent this message (local part of email). Never a raw ID.</summary>
    [ObservableProperty]
    private string? _userDisplayName;

    /// <summary>Up to two initials for the user avatar (Phase 137; same rule as Web).</summary>
    public string UserInitial => AvatarText.Initials(UserDisplayName ?? SenderLabel);

    /// <summary>
    /// Display label for the message sender. Shows "Provider / model" for assistant
    /// messages once the turn completes, falls back to "Sovrant" while streaming.
    /// </summary>
    public string SenderLabel
    {
        get
        {
            if (Role == "user") return string.IsNullOrEmpty(UserDisplayName) ? "You" : UserDisplayName;
            if (ProviderName is not null && ModelName is not null)
                return $"{ProviderName} · {FormatModelName(ModelName)}";
            if (ModelName is not null)
                return FormatModelName(ModelName);
            return "Sovrant";
        }
    }

    /// <summary>Formats a model ID for display (e.g. "deepseek/deepseek-chat:free" → "deepseek-chat:free").</summary>
    private static string FormatModelName(string model)
    {
        // Strip the provider prefix (e.g. "deepseek/" from "deepseek/deepseek-chat:free").
        var slash = model.LastIndexOf('/', StringComparison.Ordinal);
        return slash >= 0 ? model[(slash + 1)..] : model;
    }

    /// <summary>Count of completed tool calls in this message.</summary>
    private int _completedToolCount;

    public ObservableCollection<ToolUseViewModel> ToolUses { get; } = [];

    // ── Phase 126 — collapsed work strip ────────────────────────────────

    /// <summary>Whether the work strip's tool-list level is expanded.</summary>
    [ObservableProperty]
    private bool _isWorkStripExpanded;

    /// <summary>ToolUseId of the tool currently showing full detail (only one at a time).</summary>
    [ObservableProperty]
    private string? _activeDetailToolId;

    public int NonPendingToolCount => ToolUses.Count(t => !t.IsPendingConfirmation);
    public int ErrorToolCount => ToolUses.Count(t => t.IsError);
    public bool HasWorkStripErrors => ErrorToolCount > 0;
    public bool HasWorkStrip => NonPendingToolCount > 0;
    /// <summary>Rotation for the work strip's chevron icon: 90° when expanded (Phase 136).</summary>
    public double WorkStripCaretAngle => IsWorkStripExpanded ? 90 : 0;
    public string WorkStripActionLabel => NonPendingToolCount == 1 ? "1 action" : $"{NonPendingToolCount} actions";
    public string WorkStripErrorLabel => ErrorToolCount == 1 ? "1 error" : $"{ErrorToolCount} errors";

    /// <summary>True when this turn has any tool call at all (pending or otherwise) — used to
    /// decide whether the answer/work-strip separator (Phase 126 #4) should render.</summary>
    public bool HasAnyToolUses => ToolUses.Count > 0;

    /// <summary>Phase 126 #4 — answer-first: shows a thin divider between the completed answer
    /// and the (now-subordinate) work strip / pending tools below it.</summary>
    public bool ShowWorkSeparator => IsComplete && HasAnyToolUses;

    public MessageViewModel()
    {
        ToolUses.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null)
                foreach (ToolUseViewModel t in e.NewItems)
                    t.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName is nameof(ToolUseViewModel.IsError)
                            or nameof(ToolUseViewModel.IsPendingConfirmation)
                            or nameof(ToolUseViewModel.Status))
                            RaiseWorkStripChanged();
                    };
            RaiseWorkStripChanged();
        };
    }

    private void RaiseWorkStripChanged()
    {
        OnPropertyChanged(nameof(NonPendingToolCount));
        OnPropertyChanged(nameof(ShowRunningTools));
        OnPropertyChanged(nameof(HasAnyToolUses));
        OnPropertyChanged(nameof(ShowWorkSeparator));
        OnPropertyChanged(nameof(ErrorToolCount));
        OnPropertyChanged(nameof(HasWorkStripErrors));
        OnPropertyChanged(nameof(HasWorkStrip));
        OnPropertyChanged(nameof(WorkStripActionLabel));
        OnPropertyChanged(nameof(WorkStripErrorLabel));
    }

    partial void OnIsWorkStripExpandedChanged(bool value) => OnPropertyChanged(nameof(WorkStripCaretAngle));

    [RelayCommand]
    private void ToggleWorkStrip() => IsWorkStripExpanded = !IsWorkStripExpanded;

    [RelayCommand]
    private void ToggleToolDetail(ToolUseViewModel tool)
    {
        var activate = ActiveDetailToolId != tool.ToolUseId;
        ActiveDetailToolId = activate ? tool.ToolUseId : null;
        foreach (var t in ToolUses)
            t.IsActiveDetail = activate && t.ToolUseId == tool.ToolUseId;
    }

    /// <summary>Artifacts auto-saved from large text blocks (not tied to a specific tool use row).</summary>
    public ObservableCollection<DocumentArtifactViewModel> StandaloneArtifacts { get; } = [];
    public bool HasStandaloneArtifacts => StandaloneArtifacts.Count > 0;

    // ── Phase 116 H — provenance ────────────────────────────────────────

    /// <summary>Turn index this message corresponds to (0-based). Used to load attributions.</summary>
    [ObservableProperty]
    private int _turnIndex;

    /// <summary>Knowledge items invoked during this turn — populated after CompleteStreaming.</summary>
    public ObservableCollection<KnowledgeAttribution> Sources { get; } = [];

    [ObservableProperty]
    private bool _hasSources;

    public void AddStandaloneArtifact(DocumentArtifactViewModel vm)
    {
        StandaloneArtifacts.Add(vm);
        OnPropertyChanged(nameof(HasStandaloneArtifacts));
    }

    partial void OnRoleChanged(string value) => IsUser = value == "user";
    partial void OnModelNameChanged(string? value) => OnPropertyChanged(nameof(SenderLabel));
    partial void OnProviderNameChanged(string? value) => OnPropertyChanged(nameof(SenderLabel));
    partial void OnIsCompleteChanged(bool value) => OnPropertyChanged(nameof(ShowWorkSeparator));

    public void StartThinking(string? prompt = null)
    {
        IsThinking = true;
        ThinkingText = PickThinkingPhrase(prompt);

        // Start elapsed timer — ticks every second.
        _stopwatch.Restart();
        ElapsedText = "0s";
        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += (_, _) => ElapsedText = FormatElapsed(_stopwatch.Elapsed);
        _elapsedTimer.Start();
    }

    public void StopThinking()
    {
        IsThinking = false;
    }

    private static string PickThinkingPhrase(string? prompt)
    {
        if (!string.IsNullOrEmpty(prompt))
        {
            var p = prompt;
            if (ContainsAny(p, "pdf", "document", "word", "excel", "spreadsheet", "powerpoint", "report"))
                return "Preparing your document...";
            if (ContainsAny(p, "create", "write", "generate", "build", "make") &&
                ContainsAny(p, "code", "script", "function", "class", "program", "app"))
                return "Writing the code...";
            if (ContainsAny(p, "search", "find", "look up", "lookup", "google", "web"))
                return "Searching the web...";
            if (ContainsAny(p, "analyze", "analyse", "review", "check", "audit", "read"))
                return "Reading and analyzing...";
            if (ContainsAny(p, "fix", "debug", "error", "bug", "issue", "problem"))
                return "Investigating the issue...";
            if (ContainsAny(p, "explain", "what", "how", "why", "describe", "tell me"))
                return "Looking that up...";
            if (ContainsAny(p, "summarize", "summarise", "summary", "recap"))
                return "Summarizing...";
            if (ContainsAny(p, "create", "make", "generate", "build", "write"))
                return "Working on your request...";
        }
        return ThinkingPhrases[RandomNumberGenerator.GetInt32(ThinkingPhrases.Length)];
    }

    private static bool ContainsAny(string text, params string[] terms) =>
        terms.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));

    public static string FriendlyToolLabel(string toolName) => toolName switch
    {
        "DocumentGenerate" => "Generate Document",
        "Artifact" => "Save File",
        "Bash" => "Run Command",
        "Read" => "Read File",
        "Write" => "Write File",
        "Edit" => "Edit File",
        "Glob" => "Find Files",
        "Grep" => "Search Files",
        "WebSearch" => "Search Web",
        "WebFetch" => "Fetch URL",
        "Agent" => "Sub-Agent",
        "Swarm" => "Coordinate Swarm",
        "TeamCreate" => "Create Team",
        "TeamRun" => "Run Team",
        "TeamDelegate" => "Delegate to Team",
        "Workflow" => "Workflow",
        "EnterPlanMode" => "Start Planning",
        "ExitPlanMode" => "Show Plan",
        "TodoWrite" => "Update Plan",
        "LoadTools" => "Load tools",
        _ => toolName,
    };

    private static string FriendlyToolStatus(string toolName) => toolName switch
    {
        "DocumentGenerate" => "Creating your document...",
        "Artifact" => "Saving file...",
        "Bash" => "Running command...",
        "Read" => "Reading file...",
        "Write" => "Writing file...",
        "Edit" => "Editing file...",
        "Glob" => "Finding files...",
        "Grep" => "Searching files...",
        "WebSearch" => "Searching the web...",
        "WebFetch" => "Fetching page...",
        "Agent" => "Working with sub-agent...",
        "Swarm" => "Coordinating swarm...",
        "TeamCreate" => "Creating team...",
        "TeamRun" => "Running team...",
        "TeamDelegate" => "Delegating task...",
        "Workflow" => "Running workflow...",
        "EnterPlanMode" => "Planning...",
        "ExitPlanMode" => "Showing you the plan...",
        "TodoWrite" => "Updating the plan...",
        "LoadTools" => "Loading tools...",
        _ => $"Running {toolName}...",
    };

    public void StartStreaming()
    {
        IsStreaming = true;
        IsComplete = false;
    }

    /// <summary>
    /// Marks the reply as finished. <paramref name="cutOff"/> is true when it did not get to its end, for example
    /// after Stop; it has no effect on a reply that already finished.
    /// </summary>
    public void CompleteStreaming(bool cutOff = false)
    {
        // Stopped before a word arrived: say so, as on the web, instead of leaving the waiting line.
        if (cutOff && IsThinking && !IsComplete && string.IsNullOrEmpty(Text))
        {
            Text = "[Stopped]";
            cutOff = false;
        }
        StopThinking();
        if (!IsComplete) IsCutOff = cutOff;
        Checks = CodeCheckText.Ended(Checks);
        CloseOpenQuestions();
        IsStreaming = false;
        IsComplete = true;
        IsExecutingTools = false;
        StopElapsedTimer();
        ActionSummary = BuildActionSummary();
    }

    private string? BuildActionSummary()
    {
        if (ToolUses.Count == 0) return null;
        var parts = new List<string>();
        var groups = ToolUses
            .Where(t => !t.IsError)
            .GroupBy(t => t.ToolName)
            .Select(g => (Label: g.Key, Count: g.Count()));
        foreach (var (label, count) in groups)
            parts.Add(count > 1 ? $"{label} ×{count}" : label);
        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private void StopElapsedTimer()
    {
        _stopwatch.Stop();
        _elapsedTimer?.Stop();
        _elapsedTimer = null;
        ElapsedText = FormatElapsed(_stopwatch.Elapsed);
    }

    private static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalMinutes >= 1)
            return $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds}s";
        return $"{(int)elapsed.TotalSeconds}s";
    }

    public void SetError(string rawError)
    {
        StopThinking();
        StopElapsedTimer();
        Checks = CodeCheckText.Ended(Checks);
        CloseOpenQuestions();
        IsStreaming = false;
        HasError = true;
        ErrorTitle = ReplyErrorText.Title(textArrived: !string.IsNullOrEmpty(Text));
        ErrorMessage = ReplyErrorText.Detail(FriendlyError(rawError), textArrived: !string.IsNullOrEmpty(Text));
        if (string.IsNullOrEmpty(Text)) return;
        IsCutOff = true;
        IsComplete = true;
    }

    /// <summary>
    /// What nobody answered before the reply ended can't be answered any more: a plan goes, and an action stays
    /// listed as stopped, without its buttons.
    /// </summary>
    private void CloseOpenQuestions()
    {
        foreach (var tool in ToolUses.Where(t => t.IsPendingConfirmation).ToList())
        {
            if (tool.IsPendingPlan)
            {
                ToolUses.Remove(tool);
                continue;
            }
            tool.IsPendingConfirmation = false;
            tool.Status = "Stopped";
            tool.IsError = true;
        }
    }

    private static string FriendlyError(string raw)
    {
        // Extract provider/model context prefix if present (e.g. "[OpenRouter · gemma-4:free] ...")
        var context = ExtractProviderContext(raw);
        var prefix = context is not null ? $"{context}: " : "";

        // No provider or model configured — most common first-run issue
        if (raw.Contains("No provider available", StringComparison.OrdinalIgnoreCase))
            return "No provider configured. Go to Settings → Providers and add an API key to get started.";

        // Credits / billing exhausted
        if (raw.Contains("insufficient_quota", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("out of credits", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("credit balance", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("402", StringComparison.Ordinal))
            return $"{prefix}API credits exhausted. Top up your account at the provider's website, or switch to a different provider in Settings.";

        // Rate limited
        if (raw.Contains("429", StringComparison.Ordinal) ||
            raw.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("too many requests", StringComparison.OrdinalIgnoreCase))
            return $"{prefix}Rate limited by the provider. Wait a moment and try again, or switch to a different model in Settings.";

        // Authentication
        if (raw.Contains("401", StringComparison.Ordinal) ||
            raw.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("Authentication", StringComparison.OrdinalIgnoreCase))
            return $"{prefix}Authentication failed. Check your API key in Settings → Providers.";

        // Access denied
        if (raw.Contains("403", StringComparison.Ordinal) ||
            raw.Contains("Forbidden", StringComparison.OrdinalIgnoreCase))
            return $"{prefix}Access denied. Your API key may not have permission for this model.";

        // Model not found
        if (raw.Contains("404", StringComparison.Ordinal) &&
            (raw.Contains("model", StringComparison.OrdinalIgnoreCase) || raw.Contains("not found", StringComparison.OrdinalIgnoreCase)))
            return $"{prefix}Model not found. It may have been removed or renamed — try selecting a different model in Settings.";

        // Context length exceeded
        if (raw.Contains("context_length", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("context length", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("maximum context", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("413", StringComparison.Ordinal))
            return $"{prefix}The conversation is too long for this model. Start a new chat or switch to a model with a larger context window.";

        // Content filtered / safety block
        if (raw.Contains("content_filter", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("content filter", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("moderated", StringComparison.OrdinalIgnoreCase))
            return $"{prefix}The request was blocked by the provider's content filter. Try rephrasing.";

        // Bad request
        if (raw.Contains("400", StringComparison.Ordinal))
            return $"{prefix}The provider rejected this request (400). Try starting a new chat or switching models.";

        // Provider-level error wrapper
        if (raw.Contains("Provider returned error", StringComparison.OrdinalIgnoreCase))
            return $"{prefix}The provider returned an error. Try again or switch to a different model in Settings.";

        // Service overloaded / unavailable
        if (raw.Contains("529", StringComparison.Ordinal) ||
            raw.Contains("503", StringComparison.Ordinal) ||
            raw.Contains("502", StringComparison.Ordinal) ||
            raw.Contains("overloaded", StringComparison.OrdinalIgnoreCase))
            return $"{prefix}The provider is temporarily overloaded. Try again in a moment.";

        if (raw.Contains("500", StringComparison.Ordinal))
            return $"{prefix}The provider hit an internal error (500). Try again.";

        // Connection errors
        if (raw.Contains("connection to the provider was lost", StringComparison.OrdinalIgnoreCase))
            return $"{prefix}The connection to the provider was lost before the reply was finished. Try again.";
        if (raw.Contains("took too long to answer", StringComparison.OrdinalIgnoreCase))
            return $"{prefix}The provider took too long to answer. Try again or switch to a different model.";
        if (raw.Contains("returned an empty response", StringComparison.OrdinalIgnoreCase))
            return $"{prefix}The model returned an empty response. This often happens when a free model is busy. Try again.";
        if (raw.Contains("connection", StringComparison.OrdinalIgnoreCase) && raw.Contains("refused", StringComparison.OrdinalIgnoreCase))
            return $"{prefix}Could not connect to the provider. Check your internet connection and the base URL in Settings.";
        if (raw.Contains("No such host", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("Name or service not known", StringComparison.OrdinalIgnoreCase))
            return $"{prefix}Could not reach the provider — check your internet connection.";

        // Timeout
        if (raw.Contains("timeout", StringComparison.OrdinalIgnoreCase) || raw.Contains("timed out", StringComparison.OrdinalIgnoreCase))
            return $"{prefix}The request timed out. The provider may be overloaded — try again.";

        // Agent hit max tool rounds
        if (raw.Contains("Maximum tool rounds", StringComparison.OrdinalIgnoreCase))
            return "The agent reached its tool use limit for this turn. Try breaking your request into smaller steps.";

        return $"{prefix}Something went wrong. {raw}";
    }

    /// <summary>
    /// Extracts the "[Provider · model]" prefix from enriched error messages.
    /// Returns e.g. "OpenRouter · gemma-4:free" or null if not present.
    /// </summary>
    private static string? ExtractProviderContext(string raw)
    {
        if (raw.Length > 2 && raw[0] == '[')
        {
            var end = raw.IndexOf(']', 1, StringComparison.Ordinal);
            if (end > 1) return raw[1..end];
        }
        return null;
    }

    public void AppendText(string chunk)
    {
        if (IsThinking) StopThinking();
        if (!IsStreaming) StartStreaming();
        Text += chunk;
    }

    public void AddToolUse(string toolName, string toolUseId)
    {
        // Stop the thinking carousel — the execution status bar takes over.
        if (IsThinking) StopThinking();

        IsExecutingTools = true;
        ExecutionStatusText = FriendlyToolStatus(toolName);

        ToolUses.Add(new ToolUseViewModel
        {
            ToolName = FriendlyToolLabel(toolName),
            ToolUseId = toolUseId,
            Status = "Running...",
        });
    }

    public void AddConfirmation(ConfirmationRequest request)
    {
        // The action asking is already listed as running: ask on that row, so it isn't counted twice.
        var label = FriendlyToolLabel(request.ToolName);
        var tool = request.Plan is null
            ? ToolUses.LastOrDefault(t => t.ToolName == label && t.PendingRequest is null && t.Status == "Running...")
            : null;
        if (tool is null)
        {
            tool = new ToolUseViewModel { ToolName = request.ToolName, ToolUseId = string.Empty };
            tool.PlanAnswered += t => ToolUses.Remove(t);
            ToolUses.Add(tool);
        }

        tool.PendingRequest = request;
        tool.Result = request.Folder?.Path ?? request.Command?.Command
            ?? (request.Plan is { } plan ? string.Join('\n', plan.Steps) : Sovrant.Runtime.Permissions.ApprovalSummary.For(request.Input));
        tool.Status = "Awaiting approval...";
        tool.IsPendingConfirmation = true;
    }

    public void UpdateToolResult(string toolUseId, string content, bool isError)
    {
        foreach (var tu in ToolUses)
        {
            if (tu.ToolUseId == toolUseId)
            {
                // The reply ended while this action waited for an answer: nobody declined it, so it stays "Stopped".
                if (tu.Status == "Stopped") break;
                tu.Result = content;
                tu.IsPendingConfirmation = false;
                tu.IsError = isError;
                tu.Status = isError ? "Error" : "Done";
                if (tu.ToolName == FriendlyToolLabel(Sovrant.Runtime.Tools.ToolGroups.LoaderName)
                    && Sovrant.Runtime.Tools.ToolGroups.LoadedLabel(content) is { } loaded)
                    tu.ToolName = loaded;
                _completedToolCount++;
                ExecutionStatusText = $"Completed {_completedToolCount}/{ToolUses.Count} tool calls";
                break;
            }
        }
    }

    /// <summary>
    /// Escapes HTML angle brackets outside of fenced code blocks so the
    /// markdown renderer doesn't try to interpret them as real HTML.
    /// </summary>
    private static string EscapeHtmlOutsideCodeBlocks(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var sb = new System.Text.StringBuilder(text.Length);
        bool inCodeBlock = false;
        foreach (var line in text.Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                inCodeBlock = !inCodeBlock;

            if (inCodeBlock)
            {
                sb.AppendLine(line);
            }
            else
            {
                // Escape < and > outside code blocks, but preserve markdown-safe uses.
                sb.AppendLine(line.Replace("<", "&lt;", StringComparison.Ordinal)
                                  .Replace(">", "&gt;", StringComparison.Ordinal));
            }
        }

        // Remove trailing newline added by AppendLine.
        if (sb.Length >= Environment.NewLine.Length)
            sb.Length -= Environment.NewLine.Length;

        return sb.ToString();
    }
}

public partial class ToolUseViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _toolName = string.Empty;

    [ObservableProperty]
    private string _toolUseId = string.Empty;

    [ObservableProperty]
    private string _status = string.Empty;

    [ObservableProperty]
    private string _result = string.Empty;

    [ObservableProperty]
    private bool _isError;

    [ObservableProperty]
    private bool _isPendingConfirmation;

    /// <summary>Phase 126 — true when this row's full detail is shown in the work strip (only one at a time).</summary>
    [ObservableProperty]
    private bool _isActiveDetail;

    /// <summary>The question to answer. It can arrive on a row already on screen, so its card is told about it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderQuestion), nameof(CommandQuestion), nameof(PlanQuestion))]
    [NotifyPropertyChangedFor(nameof(IsPendingTool), nameof(IsPendingFolder), nameof(IsPendingCommand), nameof(IsPendingPlan))]
    private ConfirmationRequest? _pendingRequest;

    /// <summary>The card for a question about a folder on disk (Phase 161), instead of the usual approval.</summary>
    public FolderQuestionViewModel? FolderQuestion => _folderQuestion ??=
        PendingRequest?.Folder is { } folder && App.Services?.GetService(typeof(IFolderService)) is IFolderService service
            ? new(folder, service, AnswerFolder)
            : null;

    private FolderQuestionViewModel? _folderQuestion;

    /// <summary>The card for a shell command (Phase 161), instead of the usual approval.</summary>
    public CommandQuestionViewModel? CommandQuestion => _commandQuestion ??=
        PendingRequest?.Command is { } options ? new(options, AnswerCommand) : null;

    private CommandQuestionViewModel? _commandQuestion;

    /// <summary>The card for a plan to approve (Phase 152), instead of the usual approval.</summary>
    public PlanQuestionViewModel? PlanQuestion => _planQuestion ??=
        PendingRequest?.Plan is { } plan ? new(plan, AnswerPlan) : null;

    private PlanQuestionViewModel? _planQuestion;

    public bool IsPendingTool => IsPendingConfirmation && PendingRequest is not ({ Folder: not null } or { Command: not null } or { Plan: not null });
    public bool IsPendingPlan => IsPendingConfirmation && PendingRequest?.Plan is not null;
    public bool IsPendingCommand => IsPendingConfirmation && PendingRequest?.Command is not null;
    public bool IsPendingFolder => IsPendingConfirmation && PendingRequest?.Folder is not null;

    partial void OnIsPendingConfirmationChanged(bool value)
    {
        OnPropertyChanged(nameof(IsPendingTool));
        OnPropertyChanged(nameof(IsPendingFolder));
        OnPropertyChanged(nameof(IsPendingCommand));
        OnPropertyChanged(nameof(IsPendingPlan));
    }

    private void AnswerCommand(Sovrant.Runtime.Permissions.ConfirmationDecision decision)
    {
        var allowed = decision != Sovrant.Runtime.Permissions.ConfirmationDecision.Deny;
        PendingRequest?.Answer(decision);
        IsPendingConfirmation = false;
        Status = allowed ? "Approved" : "Denied";
        IsError = !allowed;
    }

    /// <summary>Raised once a plan is answered. The tool that asked has its own line with the answer, so this one goes.</summary>
    internal event Action<ToolUseViewModel>? PlanAnswered;

    private void AnswerPlan(Sovrant.Runtime.Permissions.PlanAnswer answer)
    {
        PlanAnswered?.Invoke(this);
        PendingRequest?.AnswerPlan(answer);
        IsPendingConfirmation = false;
    }

    private void AnswerFolder(FolderAnswer answer)
    {
        var allowed = answer.Choice != FolderChoice.Decline;
        if (allowed)
            Result = answer.Folder ?? PendingRequest?.Folder?.Folder ?? Result;
        PendingRequest?.AnswerFolder(answer);
        IsPendingConfirmation = false;
        Status = allowed ? "Allowed" : "Declined";
        IsError = !allowed;
    }

    public bool HasResult => !string.IsNullOrEmpty(Result);

    public bool IsStatusDone => !IsError && (Status == "Done" || Status is "Approved" or "Allowed");
    public bool IsStatusError => IsError || Status == "Denied";
    public bool IsStatusRunning => !IsStatusDone && !IsStatusError;

    /// <summary>
    /// Phase 66 — populated from the JSON result of document-generation tools
    /// (<c>DocumentGenerate</c>, <c>DocumentFromTemplate</c>, <c>DocumentPackage</c>).
    /// Empty for every other tool.
    /// </summary>
    public ObservableCollection<DocumentArtifactViewModel> DocumentArtifacts { get; } = new();

    public bool HasDocumentArtifacts => DocumentArtifacts.Count > 0;

    partial void OnResultChanged(string value)
    {
        RebuildDocumentArtifacts();
        OnPropertyChanged(nameof(HasResult));
    }

    partial void OnToolNameChanged(string value) => RebuildDocumentArtifacts();

    partial void OnStatusChanged(string value)
    {
        OnPropertyChanged(nameof(IsStatusDone));
        OnPropertyChanged(nameof(IsStatusError));
        OnPropertyChanged(nameof(IsStatusRunning));
    }

    partial void OnIsErrorChanged(bool value)
    {
        OnPropertyChanged(nameof(IsStatusDone));
        OnPropertyChanged(nameof(IsStatusError));
        OnPropertyChanged(nameof(IsStatusRunning));
    }

    private void RebuildDocumentArtifacts()
    {
        DocumentArtifacts.Clear();
        if (!DocumentArtifactParser.ProducesArtifacts(ToolName) || string.IsNullOrWhiteSpace(Result))
        {
            OnPropertyChanged(nameof(HasDocumentArtifacts));
            return;
        }
        foreach (var art in DocumentArtifactParser.Parse(ToolName, Result))
            DocumentArtifacts.Add(art);
        OnPropertyChanged(nameof(HasDocumentArtifacts));
    }

    [RelayCommand]
    private void Approve()
    {
        PendingRequest?.Approve();
        IsPendingConfirmation = false;
        Status = "Approved";
    }

    [RelayCommand]
    private void ApproveForTurn()
    {
        PendingRequest?.ApproveForTurn();
        IsPendingConfirmation = false;
        Status = "Approved (turn)";
    }

    [RelayCommand]
    private void Deny()
    {
        PendingRequest?.Deny();
        IsPendingConfirmation = false;
        Status = "Denied";
        IsError = true;
    }
}
