namespace Sovrant.Runtime.Conversation;

/// <summary>A discriminated union of events emitted by the conversation runtime during a turn.</summary>
public abstract partial record RuntimeEvent
{
    private RuntimeEvent() { }

    /// <summary>What went wrong, for places that can only show a message; null when this event isn't a failure.</summary>
    public string? Failure => this switch
    {
        RuntimeError e => e.Message,
        EngineUnavailable e => $"{e.Engine} could not start, so the message was not sent. An admin can choose the engine for new chats in Governance.",
        _ => null,
    };

    /// <summary>Emitted after routing resolves the provider, before any text streams.</summary>
    /// <param name="Model">The model that answers.</param>
    /// <param name="ProviderName">Who runs it.</param>
    /// <param name="Engine">The name of the engine the chat runs on, or null for Sovrant's own.</param>
    public sealed record ModelSelected(string Model, string ProviderName, string? Engine = null) : RuntimeEvent;

    /// <summary>The engine this chat runs on could not start. The message was not saved or sent.</summary>
    public sealed record EngineUnavailable(string Engine) : RuntimeEvent;

    /// <summary>A streaming text chunk from the model.</summary>
    public sealed record TextChunk(string Text) : RuntimeEvent;

    /// <summary>The model has requested a tool invocation.</summary>
    public sealed record ToolUseRequested(
        string ToolUseId,
        string ToolName,
        System.Text.Json.JsonElement Input) : RuntimeEvent;

    /// <summary>A tool has been executed and its result is available.</summary>
    public sealed record ToolResult(
        string ToolUseId,
        string ToolName,
        string Content,
        bool IsError) : RuntimeEvent;

    /// <summary>An integration offers a screen of its own for a tool call. Only sent where views can be shown.</summary>
    public sealed record ViewOffered(string ToolUseId, Mcp.Views.IntegrationView View) : RuntimeEvent;

    /// <summary>The model needs a group of tools that is off for this chat: the person can turn it on.</summary>
    public sealed record ToolGroupNeeded(string GroupId, string GroupName) : RuntimeEvent;

    /// <summary>The model turn is complete.</summary>
    public sealed record TurnComplete(
        string? StopReason,
        int InputTokens,
        int OutputTokens,
        string? Model = null,
        string? ProviderName = null) : RuntimeEvent;

    /// <summary>Cost estimate for a completed turn (emitted after <see cref="TurnComplete"/> when cost tracking is enabled).</summary>
    public sealed record TurnCost(
        decimal? EstimatedUsd,
        string Source) : RuntimeEvent;

    /// <summary>A tool was denied by the permission policy.</summary>
    public sealed record PermissionDenied(
        string ToolName,
        string Reason) : RuntimeEvent;

    /// <summary>An error occurred during the turn.</summary>
    public sealed record RuntimeError(string Message) : RuntimeEvent;

    /// <summary>
    /// The runtime auto-saved a large text block that the model wrote directly
    /// into chat (instead of calling the Artifact tool). Emitted after the text
    /// stream so the UI can render a download card alongside the inline text.
    /// </summary>
    public sealed record ArtifactWritten(
        string Path,
        string Format,
        long SizeBytes,
        Uri? AccessUrl,
        string RunId,
        string WorkspaceId,
        string ProjectId) : RuntimeEvent;

    /// <summary>
    /// An MCP server requires OAuth authorization before it can be used.
    /// The authorization URL should be surfaced to the user so they can complete the flow.
    /// </summary>
    public sealed record AuthRequired(string ServerName, Uri AuthorizationUrl) : RuntimeEvent;

    // ── Phase 59 events ─────────────────────────────────────────────────

    /// <summary>
    /// Phase 59d — emitted immediately after the intent gate classifies the
    /// user's message. Tells the UI what the system thinks the user wants so
    /// the user sees "I'll create a PDF report" before any tool runs.
    /// </summary>
    public sealed record IntentNarrated(string Narration) : RuntimeEvent;

    /// <summary>
    /// Phase 59a — the intent gate determined the user's message is ambiguous
    /// and needs clarification before tools can be exposed.
    /// </summary>
    public sealed record ClarificationNeeded(string Question) : RuntimeEvent;

    /// <summary>
    /// Phase 59b — a plan has been produced and is being presented to the user
    /// for review and optional approval before execution begins.
    /// </summary>
    public sealed record PlanPresented(
        string PlanId,
        string FormattedPlan,
        bool RequiresApproval) : RuntimeEvent;

    /// <summary>Phase 59b — the user approved the presented plan.</summary>
    public sealed record PlanApproved(string PlanId) : RuntimeEvent;

    /// <summary>Phase 59b — the user rejected the presented plan.</summary>
    public sealed record PlanRejected(string PlanId, string? Reason) : RuntimeEvent;

    /// <summary>
    /// Phase 59e — progress update for a step within a plan execution,
    /// streamed to UIs so the user can track what the system is doing.
    /// </summary>
    public sealed record StepProgress(
        int Current,
        int Total,
        string Intent,
        string Status) : RuntimeEvent;

    /// <summary>
    /// Phase 152 — the plan this reply works through, whole, each time a step changes. Chats show it as one card.
    /// </summary>
    public sealed record PlanUpdated(IReadOnlyList<PlanStep> Steps) : RuntimeEvent;

    /// <summary>
    /// Phase 148 — older messages were summarised so the conversation fits the model's context
    /// window. Chats show a short note; the full messages stay in the saved conversation.
    /// </summary>
    public sealed record HistoryCompacted(int SummarisedMessages) : RuntimeEvent;

    /// <summary>
    /// Phase 165 — the checks of the code changes in this reply, whole, each time one changes. The last one stands.
    /// </summary>
    /// <param name="Folder">The folder they run in.</param>
    /// <param name="State">How they stand as a whole.</param>
    /// <param name="Checks">Each command, with what it returned.</param>
    /// <param name="Reason">Why the changes were not checked, or null.</param>
    public sealed record CodeChecks(
        string Folder, Checks.CodeChecksState State, IReadOnlyList<Checks.CodeCheck> Checks, string? Reason = null) : RuntimeEvent;

    /// <summary>Phase 165 — the folder's own instructions that this reply followed.</summary>
    public sealed record InstructionsFollowed(string Folder, string FileName, string Text, bool Cut) : RuntimeEvent;

    /// <summary>Phase 165 — the reply reached the limit for one reply; the person can ask it to continue.</summary>
    public sealed record ReplyLimitReached(string Limit) : RuntimeEvent;
}
