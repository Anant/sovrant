using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Session;
using SessionItem = Sovrant.Runtime.Session.SessionListItem;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 133 — conversation folders in the Desktop sidebar: the FOLDERS / UNFILED
/// tree, search across folders, ⋯ menu actions, drag and drop, and the open
/// conversation's folder path for the chat header. Tree logic and rules come from
/// <see cref="SessionFolderTree"/> / <see cref="SessionFolderRules"/>, shared with Web.
/// </summary>
public partial class SidebarViewModel
{
    private SessionSidebarService? _folderService;
    private SessionSidebarService FolderService => _folderService ??= SessionSidebarService.From(App.Services);

    /// <summary>
    /// Phase 149 - what the palette's "Go to" list shows for <paramref name="query"/>: matching projects and conversations
    /// from what the sidebar has loaded, plus the New project / New chat actions. An empty query lists only the actions.
    /// </summary>
    public IReadOnlyList<PaletteTarget> PaletteTargets(string query)
    {
        var q = query.Trim();
        var list = new List<PaletteTarget>();
        if (q.Length > 0)
        {
            list.AddRange(_projects.Where(p => p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(5)
                .Select(p => new PaletteTarget("Project", p.ProjectId, p.Name, p.IsPrivate ? "Private project" : "Team project")));
            list.AddRange(_sessionItems.Where(s => SessionFolderTree.DisplayTitle(s).Contains(q, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.UpdatedAt).Take(8)
                .Select(s => new PaletteTarget("Conversation", s.SessionId, SessionFolderTree.DisplayTitle(s),
                    _projects.FirstOrDefault(p => p.ProjectId == s.ProjectId)?.Name ?? "No project")));
        }
        if (q.Length == 0 || "new project".Contains(q, StringComparison.OrdinalIgnoreCase))
            list.Add(new PaletteTarget("Action", "new-project", "New project", "Create a project"));
        if (q.Length == 0 || "new chat".Contains(q, StringComparison.OrdinalIgnoreCase))
            list.Add(new PaletteTarget("Action", "new-chat", "New chat", NewChatTooltip));
        if (q.Length == 0 || "all projects".Contains(q, StringComparison.OrdinalIgnoreCase))
            list.Add(new PaletteTarget("Action", "all-projects", "All projects", "Open the projects list"));
        if (q.Length == 0 || "keyboard shortcuts".Contains(q, StringComparison.OrdinalIgnoreCase))
            list.Add(new PaletteTarget("Action", "shortcuts", "Keyboard shortcuts", "Show the shortcuts sheet"));
        return list;
    }

    /// <summary>Supplies the sidebar service directly instead of building it from the app container (used by headless UI tests).</summary>
    public void UseFolderService(SessionSidebarService service) => _folderService = service;

    private IReadOnlyList<SessionFolder> _folders = [];
    private IReadOnlyList<SessionItem> _sessionItems = [];
    private HashSet<string> _expanded = new(StringComparer.Ordinal);
    private bool _expandedLoaded;
    private string? _revealed; // the open conversation, and where it was, the last time the tree was opened up to it

    private static string? RevealKey(SessionListItem? chat) =>
        chat is null ? null : $"{chat.SessionId}|{chat.ProjectId}|{chat.FolderId}";

    private void ExpandScope(SidebarScope scope)
    {
        if (scope.Kind == SidebarScopeKind.Project && scope.ProjectId is { } id)
            _expanded.Add(id);
    }
    private int _hoverExpandGeneration;

    public ObservableCollection<SessionTreeRowViewModel> FolderRows { get; } = [];
    /// <summary>Phase 149 - the Recent list, in date groups ("Today", "Yesterday", ...).</summary>
    public ObservableCollection<RecentGroupViewModel> RecentGroups { get; } = [];
    private IReadOnlyList<SidebarProject> _projects = [];
    public ObservableCollection<SessionTreeRowViewModel> SearchRows { get; } = [];

    /// <summary>Phase 135 — the 5 most recent conversations, for the collapsed rail's Chat flyout.</summary>
    public ObservableCollection<SessionTreeRowViewModel> RecentConversations { get; } = [];

    /// <summary>Move picker + name prompt, rendered as a window-wide overlay by MainWindow.</summary>
    public SessionFolderDialogViewModel FolderDialog { get; } = new();

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string? _folderError;

    [ObservableProperty]
    private bool _hasFolders;

    [ObservableProperty]
    private string _recentHeader = "Recent · all conversations";

    [ObservableProperty]
    private string _recentEmptyText = "No recent conversations";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllScope), nameof(NewChatTooltip))]
    private SidebarScope _scope = SidebarScope.All;

    /// <summary>"All conversations" row is the current selection.</summary>
    public bool IsAllScope => Scope.Kind == SidebarScopeKind.All;

    /// <summary>Tooltip for the New chat row: it files the chat in the selected project.</summary>
    public string NewChatTooltip => $"New chat in {ProjectSidebarTree.ScopeLabel(Scope, _projects)}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTopValidDrop), nameof(IsTopRefusedDrop))]
    private bool _isTopDropTarget;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnfiledValidDrop), nameof(IsUnfiledRefusedDrop))]
    private bool _isUnfiledDropTarget;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTopValidDrop), nameof(IsTopRefusedDrop), nameof(IsUnfiledValidDrop), nameof(IsUnfiledRefusedDrop), nameof(HasTopDropRefusal), nameof(HasUnfiledDropRefusal))]
    private string? _headDropRefusal;

    public bool IsTopValidDrop => IsTopDropTarget && HeadDropRefusal is null;
    public bool IsTopRefusedDrop => IsTopDropTarget && HeadDropRefusal is not null;
    public bool IsUnfiledValidDrop => IsUnfiledDropTarget && HeadDropRefusal is null;
    public bool IsUnfiledRefusedDrop => IsUnfiledDropTarget && HeadDropRefusal is not null;
    public bool HasTopDropRefusal => IsTopDropTarget && HeadDropRefusal is not null;
    public bool HasUnfiledDropRefusal => IsUnfiledDropTarget && HeadDropRefusal is not null;

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);
    public bool IsBrowsing => !IsSearching;
    public bool HasRecent => RecentGroups.Count > 0;
    public bool HasProjects => _projects.Count > 0;
    public bool HasSearchRows => SearchRows.Count > 0;
    public bool HasFolderError => !string.IsNullOrEmpty(FolderError);

    // ── open conversation (chat header) ─────────────────────────────────────

    [ObservableProperty]
    private string? _currentSessionId;

    [ObservableProperty]
    private string _currentPath = "Unfiled";

    [ObservableProperty]
    private string _currentTitle = SessionFolderTree.UntitledText;

    public ObservableCollection<SessionLabel> CurrentLabels { get; } = [];

    private string? _currentFolderId;

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(IsBrowsing));
        RebuildRows();
    }

    partial void OnFolderErrorChanged(string? value) => OnPropertyChanged(nameof(HasFolderError));

    partial void OnCurrentSessionIdChanged(string? value)
    {
        foreach (var row in AllRows())
            row.IsCurrent = row.IsSession && row.Id == value;
        UpdateCurrentHeader();
    }

    // ── loading ─────────────────────────────────────────────────────────────

    private DateTimeOffset _lastExternalRefresh = DateTimeOffset.MinValue;

    /// <summary>
    /// Reloads the folder tree to pick up changes made elsewhere (e.g. on Web, which
    /// shares the same database). Called when the Chat menu opens and when the window
    /// regains focus; throttled so focus flicker doesn't trigger repeated reloads.
    /// </summary>
    public Task RefreshFromOtherSurfacesAsync()
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _lastExternalRefresh < TimeSpan.FromSeconds(2))
            return Task.CompletedTask;
        _lastExternalRefresh = now;
        return LoadSessionsAsync();
    }

    private async Task LoadSessionsAsync()
    {
        var me = App.SovrantUserId;
        try
        {
            if (!_expandedLoaded)
            {
                _expanded = await FolderService.LoadExpandedAsync(me).ConfigureAwait(false);
                _expandedLoaded = true;
            }
            var snapshot = await FolderService.LoadAsync(me, ActiveContext.ActiveWorkspaceId).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _folders = snapshot.Folders;
                _sessionItems = snapshot.Sessions;
                _projects = snapshot.VisibleProjects;
                // The selected project may have been archived, deleted or hidden from this person.
                if (Scope.Kind == SidebarScopeKind.Project && _projects.All(p => p.ProjectId != Scope.ProjectId))
                    ActiveContext.SetScope(SidebarScope.All);
                var current = _sessionItems.FirstOrDefault(s => s.SessionId == CurrentSessionId);
                // Open the tree down to the open conversation when it is first shown or has moved, not on every reload:
                // a folder closed by hand stays closed.
                var reveal = RevealKey(current);
                if (current is not null && reveal != _revealed)
                {
                    if (current.FolderId is { } folderId)
                        _expanded.UnionWith(SessionFolderTree.AncestorsOf(_folders, folderId));
                    if (current.ProjectId is { } currentProject && _projects.Any(p => p.ProjectId == currentProject))
                        _expanded.Add(currentProject);
                }
                _revealed = reveal;
                RebuildRows();
                UpdateCurrentHeader();
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => FolderError = $"Couldn't load conversations: {ex.Message}");
        }
    }

    private bool _rebuildAfterDrag;

    /// <param name="duringDrag">Only the hover-to-expand step rebuilds while a drag is in progress.</param>
    private void RebuildRows(bool duringDrag = false)
    {
        // A reload (window focus, a run finishing) must not replace the rows under the pointer in the middle of a drag:
        // the row being hovered would vanish and the cursor would turn into a stop sign. Do it when the drag ends.
        if (DragRow is not null && !duringDrag)
        {
            _rebuildAfterDrag = true;
            return;
        }
        RecentHeader = ProjectSidebarTree.RecentTitle(Scope);
        RecentEmptyText = _sessionItems.Count == 0 ? "No recent conversations" : "Nothing here yet";

        Fill(FolderRows, IsSearching ? [] : ProjectSidebarTree.ProjectRows(_projects, _folders, _sessionItems, _expanded), inTree: true);
        Fill(SearchRows, IsSearching ? SessionFolderTree.SearchRows(_folders, _sessionItems, SearchText) : []);

        RecentGroups.Clear();
        if (!IsSearching)
        {
            foreach (var group in ProjectSidebarTree.RecentGroups(_sessionItems, _projects, Scope, DateTimeOffset.Now))
            {
                var vm = new RecentGroupViewModel(group.Title);
                Fill(vm.Rows, group.Rows);
                RecentGroups.Add(vm);
            }
        }
        Fill(RecentConversations, _sessionItems.OrderByDescending(s => s.UpdatedAt).Take(5)
            .Select(s => new SessionTreeRow(SessionTreeRowKind.Session, s.SessionId, SessionFolderTree.DisplayTitle(s), 0, s.FolderId, ProjectId: s.ProjectId))
            .ToList());
        OnPropertyChanged(nameof(HasRecent));
        OnPropertyChanged(nameof(HasProjects));
        OnPropertyChanged(nameof(HasSearchRows));
        OnPropertyChanged(nameof(NewChatTooltip));
    }

    private void Fill(ObservableCollection<SessionTreeRowViewModel> target, IReadOnlyList<SessionTreeRow> rows, bool inTree = false)
    {
        target.Clear();
        foreach (var row in rows)
        {
            var vm = new SessionTreeRowViewModel(row)
            {
                InTree = inTree,
                IsCurrent = row.Kind == SessionTreeRowKind.Session && row.Id == CurrentSessionId,
                IsRunning = row.Kind == SessionTreeRowKind.Session && (_activeSessions?.HasSession(row.Id) ?? false),
                CanAddSubfolder = row.Kind == SessionTreeRowKind.Folder
                    && SessionFolderRules.DepthOf(_folders, row.Id) < SessionFolderRules.MaxDepth,
                DeleteHint = row.Kind == SessionTreeRowKind.Folder ? DeleteHintFor(row.FolderId) : null,
            };
            target.Add(vm);
        }
    }

    private IEnumerable<SessionTreeRowViewModel> AllRows() => FolderRows.Concat(RecentGroups.SelectMany(g => g.Rows)).Concat(SearchRows);

    private void RefreshRunningStates()
    {
        foreach (var row in AllRows())
            row.IsRunning = row.IsSession && (_activeSessions?.HasSession(row.Id) ?? false);
    }

    /// <summary>The project of the open conversation, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentProject))]
    private string? _currentProjectId;

    public bool HasCurrentProject => CurrentProjectId is not null;

    /// <summary>The open conversation was read again; it may have moved to another project.</summary>
    public event EventHandler? CurrentHeaderChanged;

    [RelayCommand]
    private void OpenCurrentProject()
    {
        if (CurrentProjectId is { } id) OpenProject(id);
    }

    private void UpdateCurrentHeader()
    {
        var item = _sessionItems.FirstOrDefault(s => s.SessionId == CurrentSessionId);
        _currentFolderId = item?.FolderId;
        var path = SessionFolderTree.PathOf(_folders, _currentFolderId);
        // A chat in a project reads "Project › Folder"; only a chat in no project is "Unfiled".
        var projectName = item?.ProjectId is { } pid ? _projects.FirstOrDefault(p => p.ProjectId == pid)?.Name : null;
        CurrentPath = projectName is null
            ? (string.IsNullOrEmpty(path) ? "Unfiled" : path)
            : string.IsNullOrEmpty(path) ? projectName : $"{projectName} › {path}";
        CurrentProjectId = projectName is null ? null : item?.ProjectId;
        CurrentHeaderChanged?.Invoke(this, EventArgs.Empty);
        CurrentTitle = item is null ? SessionFolderTree.UntitledText : SessionFolderTree.DisplayTitle(item);
        CurrentLabels.Clear();
        foreach (var label in item?.Labels ?? [])
            CurrentLabels.Add(label);
    }

    private async Task SaveExpandedAsync()
    {
        try { await FolderService.SaveExpandedAsync(App.SovrantUserId, _expanded).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* remembering open folders is best-effort */ }
    }

    /// <summary>Runs a folder/conversation change, shows a refusal inline, then reloads the tree.</summary>
    private async Task RunFolderChangeAsync(Func<Task> change)
    {
        try
        {
            FolderError = null;
            await change().ConfigureAwait(false);
        }
        catch (SessionFolderException ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => FolderError = ex.Message);
        }
        await LoadSessionsAsync().ConfigureAwait(false);
    }
}
