using Sovrant.Runtime.Permissions;

namespace Sovrant.Runtime.Conversation;

/// <summary>
/// Per-session configuration overlay that shadows global server defaults.
/// Each pooled session carries its own <see cref="SessionConfig"/> so that
/// model and permission mode changes are scoped to a single session.
/// </summary>
public sealed class SessionConfig
{
    /// <summary>The conversation this config belongs to (set by the session pool). Phase 145: approvals are routed by it.</summary>
    public string? SessionId { get; set; }

    /// <summary>The workspace picked in the app, for a conversation that isn't filed in a project.</summary>
    public string? WorkspaceId { get; set; }

    /// <summary>Who owns the conversation (set by the session pool), or null for single-user hosts.</summary>
    public string? OwnerUserId { get; set; }

    /// <summary>
    /// Phase 145: the shared, admin-configured provider profile this conversation uses (the member's
    /// pick), or null for the install default. <c>SessionProviderRouter</c> routes by it.
    /// </summary>
    public string? ProviderProfileId { get; set; }

    /// <summary>
    /// The person has to have picked a model for this conversation. On a shared server, one with no pick then
    /// fails instead of using the install's provider.
    /// </summary>
    public bool MustPickModel { get; set; }

    /// <summary>A model a client asked this conversation to use, in place of its owner's pick.</summary>
    public string? RequestedModel { get; set; }

    private volatile string? _model;
    private volatile int _permissionModeInt = -1; // -1 = use global default

    /// <summary>The mode that was in force when Plan mode was entered by the model, if it was.</summary>
    public PermissionMode? ModeBeforePlan { get; set; }

    /// <summary>
    /// The person works in Plan mode and approved one plan. Approving covers that plan only, so the
    /// conversation goes back to Plan mode when the reply ends.
    /// </summary>
    public bool LeftPlanModeForReply { get; set; }

    private IReadOnlyList<string>? _allowedMcpServers;
    private HashSet<string>? _allowedMcpServersSet;

    /// <summary>
    /// Names of MCP servers whose tools are exposed to the LLM for this session.
    /// <see langword="null"/> means no gating — every connected server's tools are available.
    /// An empty list disables all MCP tools.
    /// </summary>
    public IReadOnlyList<string>? AllowedMcpServers
    {
        get => _allowedMcpServers;
        set
        {
            _allowedMcpServers = value;
            _allowedMcpServersSet = value is null
                ? null
                : new HashSet<string>(value, StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// Set-backed view of <see cref="AllowedMcpServers"/> for O(1) membership
    /// tests in hot paths. Rebuilt only when the list is reassigned.
    /// </summary>
    internal IReadOnlySet<string>? AllowedMcpServersSet => _allowedMcpServersSet;

    /// <summary>
    /// The person's Auto, On or Off choices for groups of tools in this chat, or null to keep what is saved with it
    /// (hosts with no tools menu). A group that isn't named is Auto.
    /// </summary>
    public IReadOnlyDictionary<string, Tools.ToolGroupMode>? ToolGroups { get; set; }

    /// <summary>
    /// When set, the session runtime uses this system prompt instead of the default Sovrant prompt.
    /// Used for agent-scoped chat sessions launched from the Agents page.
    /// </summary>
    public string? SystemPromptOverride { get; set; }

    /// <summary>
    /// Name of the agent template this session is scoped to, if any.
    /// Informational — used for display in the sidebar and Command Center.
    /// </summary>
    public string? AgentName { get; set; }

    /// <summary>
    /// Per-session model override. <see langword="null"/> means use the global default.
    /// </summary>
    public string? Model
    {
        get => _model;
        set => _model = value;
    }

    /// <summary>
    /// Per-session permission mode override. <see langword="null"/> means use the global default.
    /// </summary>
    public PermissionMode? PermissionMode
    {
        get
        {
            var v = _permissionModeInt;
            return v < 0 ? null : (PermissionMode)v;
        }
        set => _permissionModeInt = value.HasValue ? (int)value.Value : -1;
    }

    /// <summary>Phase 158: the owner's limit for one reply, or null for the install default.</summary>
    public int? MaxTokens { get; set; }

    /// <summary>Phase 158: the owner's web search, or null for the install default.</summary>
    public Sovrant.Api.Config.WebSearchBackend? WebSearch { get; set; }

    /// <summary>Phase 158: whether an unclear message is asked about before it is sent.</summary>
    public bool IntentCheck { get; set; } = true;

    /// <summary>
    /// Phase 150: true when whoever shows this conversation can draw charts, forms and follow-up buttons, and the person wants them. Off unless an app
    /// turns it on, so that a surface which only prints text is never sent one.
    /// </summary>
    public bool ReplyCharts { get; set; }

    /// <summary>Phase 165: whether the working folder's AGENTS.md or CLAUDE.md is followed.</summary>
    public bool FollowFolderInstructions { get; set; } = true;

    /// <summary>Phase 165: whether code changes are built and tested before the reply is finished.</summary>
    public bool CheckCodeChanges { get; set; } = true;

    /// <summary>Phase 102: true when whoever shows this conversation can show an integration's view and Governance allows it.</summary>
    public bool ReplyViews { get; set; }

    private long _totalInputTokens;
    private long _totalOutputTokens;

    /// <summary>Total input tokens consumed across all turns in this session.</summary>
    public long TotalInputTokens => Interlocked.Read(ref _totalInputTokens);

    /// <summary>Total output tokens generated across all turns in this session.</summary>
    public long TotalOutputTokens => Interlocked.Read(ref _totalOutputTokens);

    /// <summary>Atomically adds <paramref name="inputTokens"/> and <paramref name="outputTokens"/> to the running totals.</summary>
    public void AddTokens(int inputTokens, int outputTokens)
    {
        if (inputTokens > 0) Interlocked.Add(ref _totalInputTokens, inputTokens);
        if (outputTokens > 0) Interlocked.Add(ref _totalOutputTokens, outputTokens);
    }
}
