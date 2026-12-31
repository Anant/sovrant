using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Desktop.Auth;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Tracks the active workspace and project context. Shared as a singleton
/// across sidebar, chat, and other views so the user always knows what
/// context they're operating in.
/// </summary>
public partial class ActiveContextViewModel : ViewModelBase
{
    private readonly IWorkspaceService _workspaceService;
    private readonly IProjectService _projectService;
    private readonly IPrincipalAccessor _principal;
    private readonly IMcpServerStore? _mcpServerStore;
    private readonly IUserPreferenceStore? _prefs;
    private readonly IWorkspaceSettingsStore? _wsSettings;

    private string UserId => _principal.UserId
        ?? Environment.GetEnvironmentVariable("SOVRANT_USER_ID")
        ?? Environment.UserName;

    [ObservableProperty]
    private string _activeWorkspaceId = string.Empty;

    [ObservableProperty]
    private string _activeWorkspaceName = "Personal";

    [ObservableProperty]
    private string _activeProjectId = string.Empty;

    [ObservableProperty]
    private string _activeProjectName = "No Project";

    [ObservableProperty]
    private bool _hasActiveProject;

    [ObservableProperty]
    private string _activeWorkspaceRole = string.Empty;

    [ObservableProperty]
    private WorkspaceOption? _selectedWorkspace;

    [ObservableProperty]
    private ProjectOption? _selectedProjectChoice;

    public ObservableCollection<WorkspaceOption> Workspaces { get; } = [];

    /// <summary>Phase 149 - the top bar's workspace picker only shows for people in more than one workspace.</summary>
    public bool HasMultipleWorkspaces => Workspaces.Count > 1;
    public ObservableCollection<ProjectOption> Projects { get; } = [];
    public ObservableCollection<ProjectOption> ProjectChoices { get; } = [];

    /// <summary>All MCP servers available in this session.</summary>
    public ObservableCollection<McpServerToggleItem> AvailableMcpServers { get; } = [];

    /// <summary>Server names the user has toggled on — read by chat, agent runs, orchestration.</summary>
    public IReadOnlyList<string> ActiveMcpServers =>
        AvailableMcpServers.Where(m => m.IsActive).Select(m => m.Name).ToList();

    /// <summary>Phase 106 — agent name bound to the current chat session, or null for base assistant.</summary>
    [ObservableProperty]
    private string? _activeAgentName;

    /// <summary>Display name for the current user (their chosen name, else the local part of their email). Never a raw ID.</summary>
    public string UserDisplayName { get; private set; } = string.Empty;

    /// <summary>Sets the user display name: the chosen one, else the local part of an email.</summary>
    public void SetCurrentUser(string emailOrId, string? chosenName = null)
    {
        var atIdx = emailOrId.IndexOf('@', StringComparison.Ordinal);
        UserDisplayName = chosenName ?? (atIdx > 0 ? emailOrId[..atIdx] : string.Empty);
    }

    /// <summary>
    /// Phase 149 — what the sidebar has selected: all conversations, "No project", or one project. Clicking a project, a
    /// folder or a conversation sets it; there is no separate project switcher.
    /// </summary>
    public SidebarScope Scope { get; private set; } = SidebarScope.All;

    /// <summary>Raised when <see cref="Scope"/> changes.</summary>
    public event Action? ScopeChanged;

    /// <summary>
    /// Phase 154: the folder the person is working in (the last folder or conversation they clicked in the rail), or
    /// <c>null</c> for the project's top level. Runs started from Agents, Orchestration or Workflows are filed here.
    /// </summary>
    public string? ActiveFolderId { get; private set; }

    /// <summary>Sets the folder runs are filed in; call after <see cref="SetScope"/> so a project change doesn't clear it.</summary>
    public void SetActiveFolder(string? folderId)
    {
        ActiveFolderId = string.IsNullOrEmpty(folderId) ? null : folderId;
        OnPropertyChanged(nameof(FilingText));
    }

    /// <summary>"Runs are filed in Pricing review / Q4" or "Runs are filed in No project" (shown beside the run button).</summary>
    public string FilingText => HasActiveProject
        ? $"Runs are filed in {ActiveProjectName}" + (ActiveFolderId is null ? string.Empty : " (current folder)")
        : "Runs are filed in No project";

    /// <summary>Selects what the sidebar shows and makes that project current for new chats.</summary>
    public void SetScope(SidebarScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (Scope == scope) return;
        Scope = scope;
        ActiveFolderId = null; // a different project: back to its top level
        OnPropertyChanged(nameof(FilingText));
        if (scope.Kind == SidebarScopeKind.Project && scope.ProjectId is { } id && Projects.FirstOrDefault(p => p.Id == id) is { } option)
            SelectedProjectChoice = option;
        else if (scope.Kind != SidebarScopeKind.Project)
            ClearProject();
        ScopeChanged?.Invoke();
    }

    /// <summary>Raised when the active context changes (workspace or project).</summary>
    public event Action? ContextChanged;

    partial void OnHasActiveProjectChanged(bool value) => OnPropertyChanged(nameof(FilingText));

    public string ContextDisplay => HasActiveProject
        ? $"{ActiveWorkspaceName} > {ActiveProjectName}"
        : ActiveWorkspaceName;

    public ActiveContextViewModel(
        IWorkspaceService workspaceService,
        IProjectService projectService,
        IPrincipalAccessor principal,
        IMcpServerStore? mcpServerStore = null,
        IUserPreferenceStore? prefs = null,
        IWorkspaceSettingsStore? wsSettings = null,
        McpServerStatusRegistry? mcpStatus = null)
    {
        _mcpStatus = mcpStatus;
        if (mcpStatus is not null)
            mcpStatus.Changed += (_, e) => Dispatcher.UIThread.Post(() => ApplyMcpStatus(e.Name));
        Workspaces.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasMultipleWorkspaces));
        _workspaceService = workspaceService;
        _projectService = projectService;
        _principal = principal;
        _mcpServerStore = mcpServerStore;
        _prefs = prefs;
        _wsSettings = wsSettings;
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            // Wait for runtime (DB migrations) before querying workspaces.
            await App.RuntimeReady.Task.ConfigureAwait(false);
            await LoadWorkspacesAsync();

            // Default to personal workspace — OnSelectedWorkspaceChanged fires LoadMcpServersAsync
            // with the resolved workspace ID, avoiding an unfiltered load before context is known.
            var personal = Workspaces.FirstOrDefault(w => w.Type.Equals("personal", StringComparison.OrdinalIgnoreCase));
            if (personal is not null)
            {
                await Dispatcher.UIThread.InvokeAsync(() => SelectedWorkspace = personal);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ActiveContext init failed: {ex.Message}");
        }
    }

    partial void OnSelectedWorkspaceChanged(WorkspaceOption? value)
    {
        if (value is null) return;
        ActiveWorkspaceId = value.Id;
        ActiveWorkspaceName = value.Name;
        MarkCurrentWorkspace(value);
        ActiveProjectId = string.Empty;
        ActiveProjectName = "No Project";
        HasActiveProject = false;
        if (Scope.Kind == SidebarScopeKind.Project) { Scope = SidebarScope.All; ScopeChanged?.Invoke(); }
        if (_principal is DesktopPrincipalAccessor dpa) dpa.WorkspaceId = value.Id;
        Environment.SetEnvironmentVariable("SOVRANT_WORKSPACE_ID", value.Id);
        Environment.SetEnvironmentVariable("SOVRANT_PROJECT_ID", null);
        OnPropertyChanged(nameof(ContextDisplay));
        _ = LoadProjectsAsync();
        _ = RefreshWorkspaceRoleAsync(value.Id);
        _ = LoadMcpServersAsync();
        ContextChanged?.Invoke();
    }

    private async Task RefreshWorkspaceRoleAsync(string workspaceId)
    {
        try
        {
            var role = await _workspaceService.GetMemberRoleAsync(workspaceId, UserId).ConfigureAwait(false);
#pragma warning disable CA1308 // display label, not a comparison key
            var label = role.HasValue ? role.Value.ToString().ToLower(CultureInfo.InvariantCulture) : string.Empty;
#pragma warning restore CA1308
            await Dispatcher.UIThread.InvokeAsync(() => ActiveWorkspaceRole = label);
        }
        catch
        {
            await Dispatcher.UIThread.InvokeAsync(() => ActiveWorkspaceRole = string.Empty);
        }
    }

    partial void OnSelectedProjectChoiceChanged(ProjectOption? value)
    {
        if (value is null) return;
        if (value.Id == string.Empty)
        {
            // "None" option selected
            ActiveProjectId = string.Empty;
            ActiveProjectName = "No Project";
            HasActiveProject = false;
            Environment.SetEnvironmentVariable("SOVRANT_PROJECT_ID", null);
        }
        else
        {
            ActiveProjectId = value.Id;
            ActiveProjectName = value.Name;
            HasActiveProject = true;
            Environment.SetEnvironmentVariable("SOVRANT_PROJECT_ID", value.Id);
        }
        OnPropertyChanged(nameof(ContextDisplay));
        ContextChanged?.Invoke();
    }

    [RelayCommand]
    private void SelectWorkspace(WorkspaceOption workspace)
    {
        SelectedWorkspace = workspace;
    }

    [RelayCommand]
    private void SelectProject(ProjectOption project)
    {
        SelectedProjectChoice = project;
    }

    [RelayCommand]
    private void ClearProject()
    {
        var none = ProjectChoices.FirstOrDefault(p => string.IsNullOrEmpty(p.Id));
        if (none is not null)
            SelectedProjectChoice = none;
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await LoadWorkspacesAsync();
        await LoadProjectsAsync();
    }

    private async Task LoadWorkspacesAsync()
    {
        try
        {
            var workspaces = await _workspaceService.ListForUserAsync(UserId);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                // Preserve the current selection by ID across the reload —
                // Clear() would orphan ComboBox.SelectedItem and reset the binding.
                var previouslySelectedId = SelectedWorkspace?.Id ?? ActiveWorkspaceId;

                Workspaces.Clear();
                WorkspaceOption? toReselect = null;
                foreach (var w in workspaces)
                {
                    var option = new WorkspaceOption
                    {
                        Id = w.WorkspaceId,
                        Name = w.Name,
                        Type = w.Type.ToString(),
                    };
                    Workspaces.Add(option);
                    if (option.Id == previouslySelectedId) toReselect = option;
                }

                // If nothing is currently selected (or the prior selection vanished),
                // default to the personal workspace so the user always sees a context.
                if (toReselect is null && string.IsNullOrEmpty(previouslySelectedId))
                {
                    toReselect = Workspaces.FirstOrDefault(
                        w => w.Type.Equals("personal", StringComparison.OrdinalIgnoreCase));
                }

                if (toReselect is not null && !ReferenceEquals(SelectedWorkspace, toReselect))
                {
                    if (string.IsNullOrEmpty(previouslySelectedId))
                    {
                        // No prior context — fire the full change pipeline so projects load.
                        SelectedWorkspace = toReselect;
                    }
                    else
                    {
                        // Restore selection without firing the project-clearing side effects
                        // of OnSelectedWorkspaceChanged — the workspace context is unchanged.
                        SetSelectedWorkspaceSilent(toReselect);
                    }
                }
            });
        }
        catch { /* best effort */ }
    }

    /// <summary>
    /// Update the selected workspace reference without re-running the
    /// "workspace changed" side effects (clearing project, reloading projects, raising
    /// ContextChanged). Used when the underlying collection was just reloaded and the
    /// active workspace itself didn't actually change.
    /// </summary>
    private void SetSelectedWorkspaceSilent(WorkspaceOption option)
    {
        // Set the backing field directly (bypassing the generated setter) so the
        // OnSelectedWorkspaceChanged side effects don't fire, then raise the
        // change notification manually so the ComboBox re-binds.
#pragma warning disable MVVMTK0034
        if (ReferenceEquals(_selectedWorkspace, option)) return;
        _selectedWorkspace = option;
#pragma warning restore MVVMTK0034
        MarkCurrentWorkspace(option);
        OnPropertyChanged(nameof(SelectedWorkspace));
    }

    private void MarkCurrentWorkspace(WorkspaceOption current)
    {
        foreach (var w in Workspaces) w.IsCurrent = ReferenceEquals(w, current);
    }

    private async Task LoadProjectsAsync()
    {
        if (string.IsNullOrEmpty(ActiveWorkspaceId)) return;
        try
        {
            var projects = await _projectService.ListAsync(ActiveWorkspaceId);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                // Preserve the current project selection by ID across the reload.
                var previouslySelectedId = SelectedProjectChoice?.Id ?? ActiveProjectId;

                Projects.Clear();
                ProjectChoices.Clear();

                var noneOption = new ProjectOption { Id = string.Empty, Name = "(None)", Slug = string.Empty };
                ProjectChoices.Add(noneOption);

                ProjectOption? toReselect = string.IsNullOrEmpty(previouslySelectedId) ? noneOption : null;
                foreach (var p in projects)
                {
                    var opt = new ProjectOption
                    {
                        Id = p.ProjectId,
                        Name = p.Name,
                        Slug = p.Slug,
                    };
                    Projects.Add(opt);
                    ProjectChoices.Add(opt);
                    if (opt.Id == previouslySelectedId) toReselect = opt;
                }

                // Default to (None) if the previously-selected project no longer exists.
                toReselect ??= noneOption;

                if (!ReferenceEquals(SelectedProjectChoice, toReselect))
                    SetSelectedProjectSilent(toReselect);
            });
        }
        catch { /* best effort */ }
    }

    private void SetSelectedProjectSilent(ProjectOption option)
    {
#pragma warning disable MVVMTK0034
        if (ReferenceEquals(_selectedProjectChoice, option)) return;
        _selectedProjectChoice = option;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(SelectedProjectChoice));
    }

    // Phase 139 — connection status for the top-bar Integrations menu.
    private readonly McpServerStatusRegistry? _mcpStatus;

    /// <summary>The most serious unavailable server in the list (credentials beat network), or null.</summary>
    public McpServerToggleItem? McpWarning => AvailableMcpServers
        .Where(m => m.HasWarning)
        .OrderBy(m => m.IsCredentialWarning ? 0 : 1)
        .FirstOrDefault();

    public bool HasMcpWarning => McpWarning is not null;
    public bool McpWarningIsCredential => McpWarning?.IsCredentialWarning == true;
    public bool McpWarningIsNetwork => HasMcpWarning && !McpWarningIsCredential;
    public string McpWarningText => McpWarning?.WarningText ?? string.Empty;

    private void ApplyMcpStatus(string name)
    {
        foreach (var item in AvailableMcpServers.Where(m => m.Name == name))
            item.Status = _mcpStatus?.Get(name);
        RaiseMcpWarningChanged();
    }

    private void RaiseMcpWarningChanged()
    {
        OnPropertyChanged(nameof(McpWarning));
        OnPropertyChanged(nameof(HasMcpWarning));
        OnPropertyChanged(nameof(McpWarningIsCredential));
        OnPropertyChanged(nameof(McpWarningIsNetwork));
        OnPropertyChanged(nameof(McpWarningText));
    }

    /// <summary>Re-loads MCP servers from the store. Call after adding/removing servers in the Integrations Gallery.</summary>
    public Task RefreshMcpServersAsync() => LoadMcpServersAsync();

    private async Task LoadMcpServersAsync()
    {
        if (_mcpServerStore is null) return;
        try
        {
            var visible = await _mcpServerStore.GetEnabledEntriesAsync(_wsSettings, ActiveWorkspaceId)
                .ConfigureAwait(false);
            var names = visible.Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

            HashSet<string> saved = new(StringComparer.Ordinal);
            if (_prefs is not null)
            {
                var raw = await _prefs.GetAsync(UserId, UserPreferenceKeys.ActiveMcpServers).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(raw))
                    saved = new HashSet<string>(
                        raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                        StringComparer.Ordinal);
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                AvailableMcpServers.Clear();
                foreach (var name in names)
                    AvailableMcpServers.Add(new McpServerToggleItem(name, saved.Contains(name), PersistMcpSelectionAsync) { Status = _mcpStatus?.Get(name) });
                RaiseMcpWarningChanged();
            });
        }
        catch { /* non-fatal */ }
    }

    private async Task PersistMcpSelectionAsync()
    {
        if (_prefs is null) return;
        try
        {
            var value = string.Join(',', ActiveMcpServers);
            await _prefs.SetAsync(UserId, UserPreferenceKeys.ActiveMcpServers, value).ConfigureAwait(false);
        }
        catch { /* best effort */ }
    }
}

public sealed partial class WorkspaceOption : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;

    /// <summary>True for the workspace you're in; the top-bar picker ticks it.</summary>
    [ObservableProperty] private bool _isCurrent;
}

public sealed class ProjectOption
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Slug { get; init; } = string.Empty;
}

/// <summary>A single MCP server entry in the active-MCPs selector.</summary>
public sealed partial class McpServerToggleItem : ObservableObject
{
    private readonly Func<Task> _onToggle;

    public string Name { get; }

    [ObservableProperty]
    private bool _isActive;

    /// <summary>How many tools it gives, shown in the chat's Tools menu.</summary>
    [ObservableProperty]
    private string _toolCountText = string.Empty;

    /// <summary>Phase 139 — set when the server couldn't connect.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning), nameof(IsCredentialWarning), nameof(IsNetworkWarning), nameof(WarningText))]
    private McpServerStatus? _status;

    public bool HasWarning => Status?.Failure is not null;
    public bool IsCredentialWarning => Status?.Failure?.Kind == McpFailureKind.Credentials;
    public bool IsNetworkWarning => HasWarning && !IsCredentialWarning;
    public string WarningText => Status?.Message ?? string.Empty;

    public McpServerToggleItem(string name, bool isActive, Func<Task> onToggle)
    {
        Name = name;
        _isActive = isActive;
        _onToggle = onToggle;
    }

    partial void OnIsActiveChanged(bool value) => _ = _onToggle();
}
