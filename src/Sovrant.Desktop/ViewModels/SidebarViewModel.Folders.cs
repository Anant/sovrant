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

    // ── row commands ────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task OpenRowAsync(SessionTreeRowViewModel row)
    {
        // Read before selecting: selecting a project opens it, and this click may be closing it.
        var open = !_expanded.Contains(row.Id);
        // Clicking anything makes its project current: there is no project switcher.
        ActiveContext.SetScope(SidebarScope.For(row.Row.ProjectId));
        // Phase 154: runs started next are filed in the folder you just clicked (or the folder a conversation sits in).
        ActiveContext.SetActiveFolder(row.IsFolder ? row.Id : row.IsSession ? row.FolderId : null);
        if (row.IsProject || row.IsFolder)
            await SetOpenAsync(row.Id, open);
        else
            ResumeSession(row.Id);
    }

    [RelayCommand]
    private void OpenProjectRow(SessionTreeRowViewModel row) => OpenProject(row.Id);

    /// <summary>Top-bar workspace picker: choose a workspace (the popover closes itself).</summary>
    [RelayCommand]
    private void PickWorkspace(WorkspaceOption option) => ActiveContext.SelectedWorkspace = option;

    /// <summary>Top-bar workspace picker footer: "Manage workspaces".</summary>
    [RelayCommand]
    private void ManageWorkspaces() => NavigationRequested?.Invoke(this, "Workspaces");

    [RelayCommand]
    private async Task TogglePinRowAsync(SessionTreeRowViewModel row)
    {
        await FolderService.SetPinnedAsync(App.SovrantUserId, row.Id, !row.Row.IsPinned).ConfigureAwait(false);
        await LoadSessionsAsync().ConfigureAwait(false);
    }

    /// <summary>Makes a project current and opens its page.</summary>
    public void OpenProject(string projectId)
    {
        ActiveContext.SetScope(SidebarScope.Of(projectId));
        NavigationRequested?.Invoke(this, $"Project:{projectId}");
    }

    /// <summary>"New project" (palette, sidebar): asks for a name and who can open it, creates it, and opens its page.</summary>
    [RelayCommand]
    private void NewProject() => FolderDialog.OpenNewProject(async (name, isPrivate) =>
    {
        var workspaceId = ActiveContext.ActiveWorkspaceId;
        if (string.IsNullOrEmpty(workspaceId))
            throw new InvalidOperationException("Your workspace is still loading. Try again in a moment.");
        var projects = App.Services.GetService(typeof(Sovrant.Runtime.Projects.IProjectService)) as Sovrant.Runtime.Projects.IProjectService
            ?? throw new InvalidOperationException("Projects aren't available.");
        var visibility = isPrivate ? Sovrant.Runtime.Projects.ProjectVisibility.Private : Sovrant.Runtime.Projects.ProjectVisibility.Team;
        var baseSlug = Slugify(name);
        Sovrant.Runtime.Projects.Project? created = null;
        for (var attempt = 0; attempt < 5 && created is null; attempt++)
        {
            var slug = attempt == 0 ? baseSlug : $"{baseSlug}-{Guid.NewGuid().ToString("N")[..4]}";
            try
            {
                created = await projects.CreateAsync(workspaceId, name, slug, null, App.SovrantUserId, visibility).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < 4 && ex.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
            {
                // slug already used in this workspace: try again with a short suffix
            }
        }
        await ActiveContext.RefreshCommand.ExecuteAsync(null).ConfigureAwait(false);
        await LoadSessionsAsync().ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() => OpenProject(created!.ProjectId));
    });

    /// <summary>"Q4 planning!" becomes "q4-planning": lowercase letters, digits and hyphens, at most 60 characters.</summary>
    public static string Slugify(string name)
    {
#pragma warning disable CA1308 // a URL slug is lowercase by design
        var chars = name.Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray();
#pragma warning restore CA1308
        var slug = System.Text.RegularExpressions.Regex.Replace(new string(chars), "-{2,}", "-").Trim('-');
        if (slug.Length == 0) slug = "project";
        return slug.Length > 60 ? slug[..60].TrimEnd('-') : slug;
    }

    /// <summary>The "All conversations" row: shows every conversation, tagged with its project.</summary>
    [RelayCommand]
    private void SelectAllConversations() => ActiveContext.SetScope(SidebarScope.All);

    /// <summary>Phase 149 - a conversation started now is filed in the selected project (null = none).</summary>
    public string? NewChatProjectId => Scope.Kind == SidebarScopeKind.Project ? Scope.ProjectId : null;

    [RelayCommand]
    private Task ToggleFolderAsync(SessionTreeRowViewModel row) => SetOpenAsync(row.Id, !_expanded.Contains(row.Id));

    private async Task SetOpenAsync(string id, bool open)
    {
        if (open)
            _expanded.Add(id);
        else
        {
            _expanded.Remove(id);
            // Closed by hand: the next reload must not open it again for the chat that is already open.
            _revealed = RevealKey(_sessionItems.FirstOrDefault(s => s.SessionId == CurrentSessionId));
        }
        RebuildRows();
        await SaveExpandedAsync();
    }

    [RelayCommand]
    private void DismissFolderError() => FolderError = null;

    [RelayCommand]
    private void NewFolder() => OpenNameDialog(
        Scope.Kind == SidebarScopeKind.Project ? $"New folder in {ProjectSidebarTree.ScopeLabel(Scope, _projects)}" : "New folder",
        "Create", string.Empty, async name =>
            await FolderService.CreateFolderInProjectAsync(App.SovrantUserId, name, null, NewChatProjectId).ConfigureAwait(false));

    [RelayCommand]
    private void NewSubfolder(SessionTreeRowViewModel row) => OpenNameDialog($"New folder in “{row.Text}”", "Create", string.Empty, async name =>
    {
        await FolderService.CreateFolderAsync(App.SovrantUserId, name, row.Id).ConfigureAwait(false);
        _expanded.UnionWith(SessionFolderTree.AncestorsOf(_folders, row.Id));
        await SaveExpandedAsync().ConfigureAwait(false);
    });

    [RelayCommand]
    private void RenameRow(SessionTreeRowViewModel row)
    {
        if (row.IsFolder)
        {
            OpenNameDialog("Rename folder", "Rename", row.Text, async name =>
                await FolderService.RenameFolderAsync(App.SovrantUserId, row.Id, name).ConfigureAwait(false));
        }
        else
        {
            var current = row.Text == SessionFolderTree.UntitledText ? string.Empty : row.Text;
            OpenNameDialog("Rename conversation", "Rename", current, async name =>
                await _sessionStore.SetTitleAsync(row.Id, SessionFolderRules.NormalizeName(name), ownerUserId: App.SovrantUserId).ConfigureAwait(false));
        }
    }

    [RelayCommand]
    private void MoveRow(SessionTreeRowViewModel row) =>
        OpenMoveDialog(row.IsFolder ? row.Id : null, row.IsSession ? row.Id : null, row.Text, row.Row.ProjectId, row.FolderId);

    /// <summary>Phase 154: the same Move dialog for a session picked elsewhere (History, a project's Sessions tab).</summary>
    /// <summary>Raised after a move is confirmed, so other lists (History) can reload.</summary>
    public event Action? SessionMoved;

    public void MoveSession(string sessionId, string title, string? projectId, string? folderId) =>
        OpenMoveDialog(null, sessionId, title, projectId, folderId);

    [RelayCommand]
    private void MoveCurrentSession()
    {
        if (CurrentSessionId is { } id)
            OpenMoveDialog(null, id, CurrentTitle, _sessionItems.FirstOrDefault(x => x.SessionId == id)?.ProjectId, _currentFolderId);
    }

    /// <summary>Deleting a folder asks first and says what happens to what is inside it (it moves up; no conversation is deleted).</summary>
    [RelayCommand]
    private void DeleteFolder(SessionTreeRowViewModel row) =>
        FolderDialog.OpenConfirm($"Delete the folder “{row.Text}”?", DeleteHintFor(row.FolderId), "Delete folder", () => DeleteFolderAsync(row));

    private async Task DeleteFolderAsync(SessionTreeRowViewModel row) =>
        await RunFolderChangeAsync(async () =>
        {
            await FolderService.DeleteFolderAsync(App.SovrantUserId, row.Id).ConfigureAwait(false);
            _expanded.Remove(row.Id);
            await SaveExpandedAsync().ConfigureAwait(false);
        });

    [RelayCommand]
    private void DeleteRowSession(SessionTreeRowViewModel row) =>
        FolderDialog.OpenConfirm($"Delete “{row.Text}”?", "This conversation and its messages will be deleted. It can't be undone.", "Delete", () => DeleteSessionAsync(row.Id));

    /// <summary>"Conversations and subfolders inside move up to …" — the delete-folder hint.</summary>
    private string DeleteHintFor(string? parentFolderId) =>
        $"Conversations and subfolders inside move up to {(parentFolderId is null ? "the top level" : $"“{_folders.FirstOrDefault(f => f.FolderId == parentFolderId)?.Name}”")}. No conversation is ever deleted.";

    // ── dialogs ─────────────────────────────────────────────────────────────

    private void OpenNameDialog(string heading, string action, string initial, Func<string, Task> submit) =>
        FolderDialog.OpenName(heading, action, initial, async name =>
        {
            await submit(name).ConfigureAwait(false);
            await LoadSessionsAsync().ConfigureAwait(false);
        });

    private List<FolderPickRowViewModel> PickRowsFor(string? movingFolderId, string? currentProject, string? currentFolder)
    {
        var rows = new List<FolderPickRowViewModel>();
        if (movingFolderId is not null)
        {
            // A folder stays in its project: pick a new parent folder there, or the project's top level.
            foreach (var r in SessionFolderTree.PickerRows(SessionFolderRules.InProject(_folders, currentProject), movingFolderId))
                rows.Add(new FolderPickRowViewModel(currentProject, r.Folder.FolderId, r.Folder.Name, r.Depth,
                    r.Refusal is null ? null : SessionFolderRules.Describe(r.Refusal.Value), r.Folder.FolderId == currentFolder));
            return rows;
        }
        foreach (var project in _projects.OrderByDescending(p => p.IsPinned).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            rows.Add(new FolderPickRowViewModel(project.ProjectId, null, project.Name, 0, null,
                project.ProjectId == currentProject && currentFolder is null, isProject: true, isPrivate: project.IsPrivate));
            foreach (var r in SessionFolderTree.PickerRows(SessionFolderRules.InProject(_folders, project.ProjectId)))
                rows.Add(new FolderPickRowViewModel(project.ProjectId, r.Folder.FolderId, r.Folder.Name, r.Depth + 1, null,
                    r.Folder.FolderId == currentFolder));
        }
        return rows;
    }

    /// <summary>
    /// The Move picker. A conversation can go to "No project", a project or one of that project's folders; a folder moves
    /// within its project. A move that would let more people read the conversation shows who, and asks whether to make it
    /// Private or keep it Shared, before anything moves.
    /// </summary>
    private void OpenMoveDialog(string? movingFolderId, string? sessionId, string title, string? currentProject, string? currentFolder)
    {
        var mover = App.Services.GetService(typeof(Sovrant.Runtime.Projects.IProjectConversationMover)) as Sovrant.Runtime.Projects.IProjectConversationMover;
        FolderDialog.OpenMove(
            $"Move “{title}”",
            movingFolderId is null
                ? "Pick No project, a project, or one of its folders. Links to its agent, workflow, and runs stay as they are."
                : "Pick where this folder and everything in it should go.",
            movingFolderId is null ? "No project" : "Top level",
            currentProject,
            currentFolder,
            PickRowsFor(movingFolderId, currentProject, currentFolder),
            isFolderMove: movingFolderId is not null,
            assess: sessionId is null || mover is null ? null : async project =>
            {
                try { return await mover.AssessAsync(App.SovrantUserId, sessionId, project).ConfigureAwait(false); }
                catch (Exception ex) when (ex is Sovrant.Runtime.Projects.ProjectException or NotSupportedException) { return Sovrant.Runtime.Projects.MoveImpact.None; }
            },
            move: async (project, folder, confirmWidening, makePrivate) =>
            {
                try
                {
                    if (movingFolderId is not null)
                        await FolderService.MoveFolderAsync(App.SovrantUserId, movingFolderId, folder).ConfigureAwait(false);
                    else if (sessionId is not null && mover is not null)
                        await mover.MoveAsync(App.SovrantUserId, sessionId, project, folder, confirmWidening, makePrivate).ConfigureAwait(false);
                    else
                        throw new SessionFolderException("That conversation can't be moved right now.");
                }
                catch (Sovrant.Runtime.Projects.ProjectException ex)
                {
                    throw new SessionFolderException(ex.Message);
                }
                catch (NotSupportedException)
                {
                    throw new SessionFolderException("Moving between projects isn't available on this storage provider yet.");
                }
                _expanded.UnionWith(project is null ? [] : [project]);
                if (folder is not null)
                    _expanded.UnionWith(SessionFolderTree.AncestorsOf(_folders, folder));
                await SaveExpandedAsync().ConfigureAwait(false);
                await LoadSessionsAsync().ConfigureAwait(false);
                SessionMoved?.Invoke();
            },
            createFolder: async (name, parent, project) =>
            {
                var created = await FolderService.CreateFolderInProjectAsync(App.SovrantUserId, name, parent, project).ConfigureAwait(false);
                await LoadSessionsAsync().ConfigureAwait(false);
                return (created.FolderId, PickRowsFor(movingFolderId, currentProject, currentFolder));
            });
    }

    // ── drag and drop (driven by SidebarView code-behind) ───────────────────

    /// <summary>
    /// The folder or project a drop on <paramref name="row"/> goes into: the row itself when it is a folder or project, or the
    /// folder (or project) that holds it when it is a conversation inside the project tree, so a conversation can be dropped
    /// onto a folder or between the conversations inside it. Null when there is nowhere to drop (the Recent list, a heading).
    /// </summary>
    public SessionTreeRowViewModel? ResolveDropTarget(SessionTreeRowViewModel? row)
    {
        if (row is null) return null;
        if (row.CanDropInto) return row;
        if (!row.InTree || !row.IsSession) return null;
        var holder = row.FolderId ?? row.Row.ProjectId;
        return holder is null ? null : FolderRows.FirstOrDefault(r => r.CanDropInto && r.Id == holder);
    }

    /// <summary>The row being dragged, or null.</summary>
    public SessionTreeRowViewModel? DragRow { get; private set; }

    public void BeginDrag(SessionTreeRowViewModel row)
    {
        DragRow = row;
        row.IsDragging = true;
    }

    /// <summary>Why dropping the dragged row into <paramref name="targetFolderId"/> is refused, or null.</summary>
    public string? DropRefusalFor(string? targetId)
    {
        if (DragRow is null || DragRow.IsSession)
            return null;
        // A folder stays in its project: it can go to a folder in the same project, or to that project's top level.
        var target = targetId is null ? null : AllRows().FirstOrDefault(r => r.Id == targetId && r.CanDropInto);
        if (target is { IsProject: true })
            return target.Id == DragRow.Row.ProjectId ? null : "A folder stays in its project. Use Move to… to choose another project.";
        if (target is { IsFolder: true } && target.Row.ProjectId != DragRow.Row.ProjectId)
            return "A folder stays in its project. Use Move to… to choose another project.";
        return SessionFolderRules.CheckMove(_folders, DragRow.Id, target is { IsProject: true } ? null : targetId) is { } e ? SessionFolderRules.Describe(e) : null;
    }

    /// <summary>Marks <paramref name="target"/> as the current drop target (or clears all when null).</summary>
    public void SetDropTarget(SessionTreeRowViewModel? target)
    {
        CancelHoverExpand();
        IsTopDropTarget = IsUnfiledDropTarget = false;
        HeadDropRefusal = null;
        foreach (var row in AllRows())
        {
            row.IsDropTarget = false;
            row.DropRefusal = null;
        }
        if (DragRow is null || target is null || !target.CanDropInto)
            return;

        target.IsDropTarget = true;
        target.DropRefusal = DropRefusalFor(target.Id);

        // Hovering a collapsed folder for ~500 ms expands it so you can drop deeper.
        if (!target.IsExpanded && target.HasChildren)
        {
            var generation = ++_hoverExpandGeneration;
            _ = Task.Delay(500).ContinueWith(_ =>
            {
                if (generation != _hoverExpandGeneration || DragRow is null) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (DragRow is null || !target.IsDropTarget) return;
                    _expanded.Add(target.Id);
                    var dragId = DragRow.Id;
                    RebuildRows(duringDrag: true);
                    // Rebuild replaced the row objects; restore the drag + target marks.
                    DragRow = AllRows().FirstOrDefault(r => r.Id == dragId) ?? DragRow;
                    DragRow.IsDragging = true;
                    if (AllRows().FirstOrDefault(r => r.Id == target.Id && r.CanDropInto) is { } again)
                    {
                        again.IsDropTarget = true;
                        again.DropRefusal = DropRefusalFor(again.Id);
                    }
                });
            }, TaskScheduler.Default);
        }
    }

    /// <summary>Marks the FOLDERS (<paramref name="top"/>) or UNFILED heading as the drop target.</summary>
    public void SetHeadDropTarget(bool top)
    {
        SetDropTarget(null);
        if (DragRow is null) return;
        IsTopDropTarget = top;
        IsUnfiledDropTarget = !top;
        HeadDropRefusal = top
            ? (DragRow.IsFolder ? DropRefusalFor(null) : "Drop conversations on a folder, or on Unfiled.")
            : (DragRow.IsSession ? null : "Drop folders on another folder, or on the Folders heading.");
    }

    /// <summary>Completes a drop into <paramref name="targetFolderId"/> (null = top level / unfiled).</summary>
    public async Task DropAsync(string? targetId, bool ontoHeading)
    {
        var drag = DragRow;
        var refusal = ontoHeading ? HeadDropRefusal : DropRefusalFor(targetId);
        var target = targetId is null ? null : AllRows().FirstOrDefault(r => r.Id == targetId && r.CanDropInto);
        EndDrag();
        if (drag is null || refusal is not null)
            return;
        var targetFolderId = target is { IsFolder: true } ? target.Id : null;
        var targetProjectId = target?.Row.ProjectId;
        if (drag.IsFolder)
        {
            if (drag.FolderId == targetFolderId) return;
            await RunFolderChangeAsync(async () =>
            {
                await FolderService.MoveFolderAsync(App.SovrantUserId, drag.Id, targetFolderId).ConfigureAwait(false);
                if (targetFolderId is not null)
                {
                    _expanded.UnionWith(SessionFolderTree.AncestorsOf(_folders, targetFolderId));
                    await SaveExpandedAsync().ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
            return;
        }

        // A conversation dropped on a project or folder moves there; if that would let more people read it,
        // the Move picker opens on that destination with the "make Private / keep Shared" choice instead.
        if (drag.Row.ProjectId == targetProjectId && drag.FolderId == targetFolderId) return;
        var mover = App.Services.GetService(typeof(Sovrant.Runtime.Projects.IProjectConversationMover)) as Sovrant.Runtime.Projects.IProjectConversationMover;
        if (mover is null) return;
        Sovrant.Runtime.Projects.MoveImpact impact;
        try { impact = await mover.AssessAsync(App.SovrantUserId, drag.Id, targetProjectId).ConfigureAwait(false); }
        catch (Exception ex) when (ex is Sovrant.Runtime.Projects.ProjectException or NotSupportedException) { impact = Sovrant.Runtime.Projects.MoveImpact.None; }
        if (impact.WidensAccess)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                OpenMoveDialog(null, drag.Id, drag.Text, drag.Row.ProjectId, drag.FolderId);
                FolderDialog.SelectDestination(targetProjectId, targetFolderId);
            });
            return;
        }
        await RunFolderChangeAsync(async () =>
        {
            try { await mover.MoveAsync(App.SovrantUserId, drag.Id, targetProjectId, targetFolderId).ConfigureAwait(false); }
            catch (Sovrant.Runtime.Projects.ProjectException ex) { throw new SessionFolderException(ex.Message); }
            catch (NotSupportedException) { throw new SessionFolderException("Moving between projects isn't available on this storage provider yet."); }
            _expanded.UnionWith(targetProjectId is null ? [] : [targetProjectId]);
            if (targetFolderId is not null)
                _expanded.UnionWith(SessionFolderTree.AncestorsOf(_folders, targetFolderId));
            await SaveExpandedAsync().ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public void EndDrag()
    {
        CancelHoverExpand();
        if (DragRow is not null)
            DragRow.IsDragging = false;
        DragRow = null;
        SetDropTarget(null);
        if (_rebuildAfterDrag)
        {
            _rebuildAfterDrag = false;
            RebuildRows();
        }
    }

    /// <summary>Invalidates any pending hover-to-expand timer.</summary>
    private void CancelHoverExpand() => _hoverExpandGeneration++;
}

/// <summary>Phase 133 — one sidebar row (folder or conversation) as Avalonia binds it.</summary>
public partial class SessionTreeRowViewModel : ViewModelBase
{
    public SessionTreeRowViewModel(SessionTreeRow row)
    {
        Row = row;
    }

    public SessionTreeRow Row { get; }
    public string Id => Row.Id;
    public string Text => Row.Text;
    public string? FolderId => Row.FolderId;
    public bool IsFolder => Row.Kind == SessionTreeRowKind.Folder;
    public bool IsProject => Row.Kind == SessionTreeRowKind.Project;

    /// <summary>Projects and folders are drop targets for a dragged conversation or folder.</summary>
    public bool CanDropInto => IsFolder || IsProject;

    /// <summary>True for a row inside the Projects tree (not the Recent list).</summary>
    public bool InTree { get; init; }

    /// <summary>Whether the pointer over this row takes part in a drag: folders and projects, and the conversations inside them.</summary>
    public bool AcceptsDrop => CanDropInto || (InTree && IsSession);
    public bool IsPrivateProject => Row.IsPrivateProject;
    public bool IsSession => Row.Kind == SessionTreeRowKind.Session;

    /// <summary>Projects and folders open and close; conversations don't.</summary>
    public bool HasChevron => IsFolder || IsProject;

    public string PinText => Row.IsPinned ? "Unpin project" : "Pin project";
    public bool IsExpanded => Row.IsExpanded;
    public bool HasChildren => Row.HasChildren;
    public int Count => Row.Count;
    public string? Meta => Row.Meta;
    public bool HasMeta => !string.IsNullOrEmpty(Row.Meta);
    public bool MetaActive => Row.MetaActive;

    /// <summary>16px per level, matching the design mock's <c>--d</c> indent.</summary>
    public Avalonia.Thickness Indent => new(6 + Row.Depth * 16, 0, 0, 0);

    /// <summary>Chevron rotation: 90° when expanded.</summary>
    public double ChevronAngle => Row.IsExpanded ? 90 : 0;

    public bool CanAddSubfolder { get; init; }

    /// <summary>Folders only: where a delete moves this folder's contents.</summary>
    public string? DeleteHint { get; init; }

    [ObservableProperty]
    private bool _isCurrent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLive), nameof(IsWaiting), nameof(IsFailed), nameof(IsDone))]
    private bool _isRunning;

    // Phase 154 - the row icon by kind and a status dot for runs (the same vocabulary as Web's rail).
    public bool IsRunSession => IsSession && Row.SessionKind is not (SessionKind.Chat or SessionKind.Webhook);
    public bool IsChatSession => IsSession && !IsRunSession;
    public string KindIcon => SessionKindDisplay.Icon(Row.SessionKind);
    public bool IsLive => IsRunSession && (IsRunning || Row.RunStatus == SessionRunStatus.Running);
    public bool IsWaiting => IsRunSession && !IsLive && Row.RunStatus == SessionRunStatus.Waiting;
    public bool IsFailed => IsRunSession && !IsLive && Row.RunStatus == SessionRunStatus.Failed;
    public bool IsDone => IsRunSession && !IsLive && Row.RunStatus == SessionRunStatus.Done;

    [ObservableProperty]
    private bool _isDragging;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValidDrop), nameof(IsRefusedDrop))]
    private bool _isDropTarget;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValidDrop), nameof(IsRefusedDrop), nameof(HasDropRefusal))]
    private string? _dropRefusal;

    public bool IsValidDrop => IsDropTarget && DropRefusal is null;
    public bool IsRefusedDrop => IsDropTarget && DropRefusal is not null;
    public bool HasDropRefusal => DropRefusal is not null;
}

/// <summary>Phase 149 - one date section of the Recent list.</summary>
public sealed class RecentGroupViewModel(string title) : ViewModelBase
{
    public string Title { get; } = title;
    public ObservableCollection<SessionTreeRowViewModel> Rows { get; } = [];
}

/// <summary>Phase 133/149 — one project or folder in the Move picker.</summary>
public partial class FolderPickRowViewModel(string? projectId, string? folderId, string name, int depth, string? refusal, bool isCurrent,
    bool isProject = false, bool isPrivate = false) : ViewModelBase
{
    public string? ProjectId { get; } = projectId;
    public string? FolderId { get; } = folderId;
    public string Name { get; } = name;
    public Avalonia.Thickness Indent { get; } = new(10 + depth * 16, 0, 0, 0);
    public string? Refusal { get; } = refusal;
    public bool IsEnabled => Refusal is null;
    public bool IsCurrent { get; } = isCurrent;
    public bool IsProject { get; } = isProject;
    public bool IsFolder => !IsProject;
    public bool IsPrivate { get; } = isPrivate;

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>
/// Phase 133 — state for the window-wide folder overlay: either the Move picker or
/// the one-field name prompt. Refusals (<see cref="SessionFolderException"/>) are
/// shown inline and keep the dialog open.
/// </summary>
public partial class SessionFolderDialogViewModel : ViewModelBase
{
    private Func<string?, string?, bool, bool, Task>? _move;
    private Func<string?, Task<Sovrant.Runtime.Projects.MoveImpact>>? _assess;
    private Func<string, string?, string?, Task<(string FolderId, IReadOnlyList<FolderPickRowViewModel> Rows)>>? _createFolder;
    private bool _isFolderMove;
    private Func<string, Task>? _submitName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    private bool _isMoveOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    private bool _isNameOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    private bool _isProjectOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    private bool _isShortcutsOpen;

    /// <summary>Phase 154 - the "Delete this conversation?" confirmation (one dialog for every delete).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    private bool _isConfirmOpen;

    [ObservableProperty] private string _confirmHeading = string.Empty;
    [ObservableProperty] private string _confirmMessage = string.Empty;
    [ObservableProperty] private string _confirmButton = "Delete";
    private Func<Task>? _confirmed;

    [ObservableProperty]
    private bool _projectIsPrivate;

    private Func<string, bool, Task>? _createProject;

    public bool IsOpen => IsMoveOpen || IsNameOpen || IsProjectOpen || IsShortcutsOpen || IsConfirmOpen;

    /// <summary>The keyboard shortcuts sheet's rows (key, what it does).</summary>
    public IReadOnlyList<string> Shortcuts { get; } =
    [
        "Ctrl K    Search conversations and projects, run commands",
        "Ctrl N    New chat (or New agent in Agents mode)",
        "Esc       Close a dialog or stop a reply",
        "Enter     Send the message",
    ];

    /// <summary>Opens the New project dialog: a name and who can open it (Team by default).</summary>
    public void OpenNewProject(Func<string, bool, Task> create)
    {
        NameValue = string.Empty;
        ProjectIsPrivate = false;
        Error = null;
        _createProject = create;
        IsMoveOpen = false;
        IsNameOpen = false;
        IsShortcutsOpen = false;
        IsProjectOpen = true;
    }

    /// <summary>Asks before something is removed. Nothing happens until the person presses the button; Cancel (the default) and Esc leave everything alone.</summary>
    public void OpenConfirm(string heading, string message, string button, Func<Task> confirmed)
    {
        ConfirmHeading = heading;
        ConfirmMessage = message;
        ConfirmButton = button;
        _confirmed = confirmed;
        IsMoveOpen = false;
        IsNameOpen = false;
        IsProjectOpen = false;
        IsShortcutsOpen = false;
        IsConfirmOpen = true;
    }

    [RelayCommand]
    private async Task ConfirmAsync()
    {
        var go = _confirmed;
        IsConfirmOpen = false;
        _confirmed = null;
        if (go is not null) await go().ConfigureAwait(true);
    }

    public void OpenShortcuts()
    {
        IsConfirmOpen = false;
        IsMoveOpen = false;
        IsNameOpen = false;
        IsProjectOpen = false;
        IsShortcutsOpen = true;
    }

    [RelayCommand] private void SetProjectTeam() => ProjectIsPrivate = false;
    [RelayCommand] private void SetProjectPrivate() => ProjectIsPrivate = true;

    [RelayCommand]
    private async Task ConfirmProjectAsync()
    {
        if (_createProject is null || string.IsNullOrWhiteSpace(NameValue)) return;
        IsBusy = true;
        try
        {
            await _createProject(NameValue.Trim(), ProjectIsPrivate).ConfigureAwait(true);
            IsProjectOpen = false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [ObservableProperty]
    private string _heading = string.Empty;

    [ObservableProperty]
    private string _subheading = string.Empty;

    [ObservableProperty]
    private string _rootLabel = "Unfiled";

    [ObservableProperty]
    private bool _isRootSelected;

    [ObservableProperty]
    private bool _isRootCurrent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => !string.IsNullOrEmpty(Error);

    [ObservableProperty]
    private string _nameValue = string.Empty;

    [ObservableProperty]
    private string _actionText = "Save";

    [ObservableProperty]
    private bool _isCreatingFolder;

    [ObservableProperty]
    private string _newFolderName = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    public ObservableCollection<FolderPickRowViewModel> PickRows { get; } = [];

    private string? _currentProject;
    private string? _currentFolder;
    private string? _targetProject;
    private string? _targetFolder;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImpact))]
    private string? _impactText;

    private Sovrant.Runtime.Projects.MoveImpact? _impact;

    /// <summary>The move would let more people read the conversation: shows who, and the Private / Shared choice.</summary>
    public bool HasImpact => ImpactText is not null;

    /// <summary>"Move and make it Private" (true, the default) or "Move, keep it Shared" (false).</summary>
    [ObservableProperty]
    private bool _makePrivate = true;

    [RelayCommand] private void ChooseMakePrivate() => MakePrivate = true;
    [RelayCommand] private void ChooseKeepShared() => MakePrivate = false;

    /// <summary>New folders need a project (a conversation can't have a folder outside one).</summary>
    public bool CanCreateFolder => _isFolderMove || _targetProject is not null;

    public bool CanMove => !IsBusy && (_targetProject != _currentProject || _targetFolder != _currentFolder);

    public void OpenMove(
        string heading, string subheading, string rootLabel, string? currentProject, string? currentFolder,
        IReadOnlyList<FolderPickRowViewModel> rows, bool isFolderMove,
        Func<string?, Task<Sovrant.Runtime.Projects.MoveImpact>>? assess,
        Func<string?, string?, bool, bool, Task> move,
        Func<string, string?, string?, Task<(string FolderId, IReadOnlyList<FolderPickRowViewModel> Rows)>> createFolder)
    {
        Heading = heading;
        Subheading = subheading;
        RootLabel = rootLabel;
        _currentProject = currentProject;
        _currentFolder = currentFolder;
        _isFolderMove = isFolderMove;
        _assess = assess;
        _move = move;
        _createFolder = createFolder;
        Error = null;
        IsCreatingFolder = false;
        NewFolderName = string.Empty;
        MakePrivate = true;
        ImpactText = null;
        _impact = null;
        IsRootCurrent = !isFolderMove && currentProject is null && currentFolder is null || isFolderMove && currentFolder is null;
        SetRows(rows);
        Choose(currentProject, currentFolder);
        IsNameOpen = false;
        IsProjectOpen = false;
        IsShortcutsOpen = false;
        IsMoveOpen = true;
    }

    public void OpenName(string heading, string action, string initial, Func<string, Task> submit)
    {
        Heading = heading;
        ActionText = action;
        NameValue = initial;
        _submitName = submit;
        Error = null;
        IsMoveOpen = false;
        IsNameOpen = true;
    }

    private void SetRows(IReadOnlyList<FolderPickRowViewModel> rows)
    {
        PickRows.Clear();
        foreach (var row in rows)
            PickRows.Add(row);
    }

    private void Choose(string? projectId, string? folderId)
    {
        _targetProject = projectId;
        _targetFolder = folderId;
        IsRootSelected = _isFolderMove ? folderId is null : projectId is null && folderId is null;
        foreach (var row in PickRows)
            row.IsSelected = row.ProjectId == projectId && row.FolderId == folderId && !(_isFolderMove && folderId is null);
        OnPropertyChanged(nameof(CanMove));
        OnPropertyChanged(nameof(CanCreateFolder));
    }

    /// <summary>Selects a destination (used when a drop needs the widening choice) and works out who would gain access.</summary>
    public void SelectDestination(string? projectId, string? folderId)
    {
        Choose(projectId, folderId);
        _ = AssessAsync();
    }

    private async Task AssessAsync()
    {
        ImpactText = null;
        _impact = null;
        if (_assess is null || !CanMove) return;
        var impact = await _assess(_targetProject).ConfigureAwait(true);
        _impact = impact;
        ImpactText = impact.WidensAccess
            ? impact.NewReaders is null
                ? "This would let everyone in the workspace read this conversation."
                : $"This would let {impact.NewReaders.Count} more {(impact.NewReaders.Count == 1 ? "person" : "people")} read this conversation: {string.Join(", ", impact.NewReaders)}."
            : null;
    }

    [RelayCommand]
    private void SelectRoot()
    {
        // "No project" for a conversation; the project's top level for a folder.
        Choose(_isFolderMove ? _currentProject : null, null);
        _ = AssessAsync();
    }

    [RelayCommand]
    private void SelectFolder(FolderPickRowViewModel row)
    {
        if (!row.IsEnabled) return;
        Choose(row.ProjectId, row.FolderId);
        _ = AssessAsync();
    }

    [RelayCommand]
    private void StartCreateFolder()
    {
        if (!CanCreateFolder) return;
        Error = null;
        IsCreatingFolder = true;
    }

    [RelayCommand]
    private async Task CreateFolderAsync()
    {
        if (_createFolder is null || string.IsNullOrWhiteSpace(NewFolderName)) return;
        try
        {
            var (id, rows) = await _createFolder(NewFolderName, _targetFolder, _targetProject).ConfigureAwait(true);
            IsCreatingFolder = false;
            NewFolderName = string.Empty;
            SetRows(rows);
            Choose(_targetProject, id);
        }
        catch (SessionFolderException ex)
        {
            Error = ex.Message;
        }
    }

    [RelayCommand]
    private async Task ConfirmMoveAsync()
    {
        if (_move is null || !CanMove) return;
        IsBusy = true;
        try
        {
            var widens = _impact is { WidensAccess: true };
            await _move(_targetProject, _targetFolder, widens && !MakePrivate, widens && MakePrivate).ConfigureAwait(true);
            IsMoveOpen = false;
        }
        catch (SessionFolderException ex)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanMove));
        }
    }

    [RelayCommand]
    private async Task ConfirmNameAsync()
    {
        if (_submitName is null || string.IsNullOrWhiteSpace(NameValue)) return;
        IsBusy = true;
        try
        {
            await _submitName(NameValue).ConfigureAwait(true);
            IsNameOpen = false;
        }
        catch (SessionFolderException ex)
        {
            Error = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Close()
    {
        IsConfirmOpen = false;
        _confirmed = null;
        IsMoveOpen = false;
        IsNameOpen = false;
        IsProjectOpen = false;
        IsShortcutsOpen = false;
    }
}
