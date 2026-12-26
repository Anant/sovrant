using Sovrant.Runtime.Session;

namespace Sovrant.Web.Services;

/// <summary>Phase 149 — which list the rail shows under the nav: projects and conversations, or the agent library and sessions.</summary>
public enum SidebarMode
{
    Chat,
    Agents,
}

/// <summary>
/// Shared state for the active workspace, project, model, and provider.
/// Registered as a singleton (one Blazor Server circuit shares a single instance).
/// Components subscribe to <see cref="OnChanged"/> to refresh when context changes.
/// </summary>
public sealed class ActiveContextService
{
    public string WorkspaceId { get; private set; } = string.Empty;
    public string WorkspaceName { get; private set; } = "Personal";
    public string WorkspaceRole { get; private set; } = string.Empty;
    public string ProjectId { get; private set; } = string.Empty;
    public string ProjectName { get; private set; } = string.Empty;

    /// <summary>Phase 158 — the signed-in person's chosen name, or null for the one in their email.</summary>
    public string? PersonName { get; private set; }

    public event Action? OnPersonNameChanged;

    public void SetPersonName(string? name)
    {
        PersonName = string.IsNullOrEmpty(name) ? null : name;
        OnPersonNameChanged?.Invoke();
    }

    /// <summary>
    /// Phase 149 — what the sidebar is showing: all conversations, those in no project, or one project. Clicking a project,
    /// one of its folders or one of its conversations selects that project (there is no separate project switcher); a project
    /// scope is also <see cref="ProjectId"/>, which new chats, agent runs and workflows start in.
    /// </summary>
    public SidebarScope Scope { get; private set; } = SidebarScope.All;

    /// <summary>Phase 149 — the rail's Chat | Agents toggle.</summary>
    public SidebarMode Mode { get; private set; } = SidebarMode.Chat;
    public string Model { get; private set; } = string.Empty;
    public string Provider { get; private set; } = string.Empty;

    /// <summary>
    /// MCP server names the user has opted into for this session.
    /// Empty list = no MCP tools exposed (opt-in by design).
    /// </summary>
    public IReadOnlyList<string> ActiveMcpServers { get; private set; } = [];

    /// <summary>The open chat's choices for groups of tools. A group that isn't named is Auto.</summary>
    public IReadOnlyDictionary<string, Sovrant.Runtime.Tools.ToolGroupMode> ToolGroups { get; private set; } =
        new Dictionary<string, Sovrant.Runtime.Tools.ToolGroupMode>();

    public void SetToolGroups(IReadOnlyDictionary<string, Sovrant.Runtime.Tools.ToolGroupMode> groups)
    {
        ToolGroups = groups;
        OnChanged?.Invoke();
    }

    /// <summary>
    /// Phase 106 — name of the agent scoped to the current chat session, or
    /// <c>null</c> when chatting with the base assistant.
    /// </summary>
    public string? ActiveAgentName { get; private set; }

    /// <summary>Fires whenever any context property changes.</summary>
    public event Action? OnChanged;

    /// <summary>Fires when workspaces or projects are created/deleted and lists need refreshing.</summary>
    public event Action? OnDataChanged;

    /// <summary>Fires when a session should be resumed in the chat page.</summary>
    public event Action<string>? OnSessionResume;

    /// <summary>Phase 149 — asks the sidebar to open its New project dialog (the first-project explainer and the palette use it).</summary>
    public event Action? OnNewProjectRequested;

    /// <summary>Phase 149 - asks the open conversation's header to open its Move dialog ("G M").</summary>
    public event Action? OnMoveCurrentRequested;

    /// <summary>Opens the Move dialog for the open conversation, if one is open.</summary>
    public void RequestMoveCurrent() => OnMoveCurrentRequested?.Invoke();

    /// <summary>Opens the New project dialog.</summary>
    public void RequestNewProject() => OnNewProjectRequested?.Invoke();

    /// <summary>Fires when the user wants to start a fresh chat (chat rail icon click).</summary>
    public event Action? OnNewSession;

    /// <summary>
    /// Session id set by <see cref="ResumeSession"/> so the Chat page can pick
    /// it up even when it hasn't been mounted yet (first click from another page).
    /// Chat clears this after consuming.
    /// </summary>
    public string? PendingResumeSessionId { get; set; }

    /// <summary>
    /// Phase 133 — the conversation open in the Chat page, so the sidebar can
    /// highlight it and the chat header can show where it's filed.
    /// </summary>
    public string? CurrentSessionId { get; private set; }

    /// <summary>Called by the Chat page whenever it switches conversation.</summary>
    public void SetCurrentSession(string? sessionId)
    {
        if (string.Equals(CurrentSessionId, sessionId, StringComparison.Ordinal))
            return;
        CurrentSessionId = sessionId;
        OnChanged?.Invoke();
    }

    /// <summary>
    /// Phase 154 - the conversation folder you are working in (set by clicking a folder or a conversation in the rail).
    /// Runs started from a library page are filed in the current project and this folder. Empty means the project's top level.
    /// </summary>
    public string? FolderId { get; private set; }

    /// <summary>Makes <paramref name="folderId"/> the current folder (or none).</summary>
    public void SetFolder(string? folderId)
    {
        var next = string.IsNullOrEmpty(folderId) ? null : folderId;
        if (next == FolderId) return;
        FolderId = next;
        OnChanged?.Invoke();
    }

    public void SetWorkspace(string id, string name, string? role = null)
    {
        WorkspaceId = id;
        WorkspaceName = name;
        WorkspaceRole = string.IsNullOrWhiteSpace(role) ? string.Empty : role;
        // Clear project when workspace changes
        ProjectId = string.Empty;
        ProjectName = string.Empty;
        FolderId = null;
        Scope = SidebarScope.All;
        OnChanged?.Invoke();
    }

    public void SetProject(string id, string name)
    {
        ProjectId = id;
        ProjectName = name;
        FolderId = null;
        Scope = string.IsNullOrEmpty(id) ? SidebarScope.All : SidebarScope.Of(id);
        OnChanged?.Invoke();
    }

    /// <summary>Selects "All conversations", "No project" or a project in the sidebar (Phase 149).</summary>
    public void SetScope(SidebarScope scope, string? projectName = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope == Scope && (scope.Kind != SidebarScopeKind.Project || ProjectId == scope.ProjectId))
            return;
        Scope = scope;
        FolderId = null;
        ProjectId = scope.Kind == SidebarScopeKind.Project ? scope.ProjectId ?? string.Empty : string.Empty;
        ProjectName = scope.Kind == SidebarScopeKind.Project ? projectName ?? ProjectName : string.Empty;
        OnChanged?.Invoke();
    }

    /// <summary>Switches the rail between the Chat list and the Agents list (Phase 149).</summary>
    public void SetMode(SidebarMode mode)
    {
        if (Mode == mode)
            return;
        Mode = mode;
        OnChanged?.Invoke();
    }

    public void SetModel(string model, string provider)
    {
        Model = model;
        Provider = provider;
        OnChanged?.Invoke();
    }

    public void SetActiveMcpServers(IReadOnlyList<string> servers)
    {
        ActiveMcpServers = servers;
        OnChanged?.Invoke();
    }

    public void SetActiveAgent(string? agentName)
    {
        ActiveAgentName = agentName;
        OnChanged?.Invoke();
    }

    /// <summary>Call after creating/deleting workspaces or projects to refresh sidebar lists.</summary>
    public void NotifyDataChanged() => OnDataChanged?.Invoke();

    /// <summary>Request the chat page to resume the given session.</summary>
    public void ResumeSession(string sessionId)
    {
        PendingResumeSessionId = sessionId;
        OnSessionResume?.Invoke(sessionId);
    }

    /// <summary>Request the chat page to start a fresh session.</summary>
    public void StartNewSession() => OnNewSession?.Invoke();
}
