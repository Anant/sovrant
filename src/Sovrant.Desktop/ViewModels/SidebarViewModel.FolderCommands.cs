using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Session;
using SessionItem = Sovrant.Runtime.Session.SessionListItem;

namespace Sovrant.Desktop.ViewModels;

// Row commands, dialogs, and drag and drop for the conversation tree.
public partial class SidebarViewModel
{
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
