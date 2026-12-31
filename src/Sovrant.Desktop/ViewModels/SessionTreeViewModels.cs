using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Session;
using SessionItem = Sovrant.Runtime.Session.SessionListItem;

namespace Sovrant.Desktop.ViewModels;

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
