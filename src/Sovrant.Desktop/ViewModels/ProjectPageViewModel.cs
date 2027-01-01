using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;
using Sovrant.Desktop.Adapters;
using Sovrant.Runtime.Preferences;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 149 — one project's page: its conversations, artifacts, documents and memory, and its settings (name, who can
/// open it, members, archive, delete). Mirrors the Web project page; rules come from <see cref="ProjectAccessRules"/>.
/// Only the project's Lead can switch Team ↔ Private; deleting shows exactly what will be removed first.
/// </summary>
public sealed partial class ProjectPageViewModel : ViewModelBase
{
    private readonly IProjectService _projects;
    private readonly IWorkspaceService _workspaces;
    private readonly IUserService _users;
    private readonly ISessionStore _sessions;
    private readonly IArtifactStore _artifacts;
    private readonly IPrincipalAccessor _principal;
    private readonly string _projectId;
    private Project? _project;
    private List<ProjectMember> _memberRecords = [];
    private List<WsMember> _wsMembers = [];
    private readonly ProjectFilesViewModel? _codeFiles;

    /// <summary>The project's code folders, for the Files tab.</summary>
    public ProjectFilesViewModel? CodeFiles => _codeFiles;

    private sealed record WsMember(string UserId, string Email, bool IsAdmin);

    public ProjectPageViewModel(string projectId, IProjectService projects, IWorkspaceService workspaces, IUserService users,
        ISessionStore sessions, IArtifactStore artifacts, IPrincipalAccessor principal,
        IProjectFiles? files = null, IFolderService? diskFolders = null)
    {
        _codeFiles = files is null ? null : new ProjectFilesViewModel(projectId, files, diskFolders);
        _projectId = projectId;
        _projects = projects;
        _workspaces = workspaces;
        _users = users;
        _sessions = sessions;
        _artifacts = artifacts;
        _principal = principal;
        _ = LoadAsync();
    }

    private static string Me => App.SovrantUserId;

    /// <summary>Opens one of the person's own conversations.</summary>
    public event Action<string>? OpenConversationRequested;

    /// <summary>Starts a new conversation filed in this project.</summary>
    public event Action? NewConversationRequested;

    /// <summary>The project was deleted; go back to the list.</summary>
    public event Action? Deleted;

    /// <summary>The project changed (renamed, visibility, archived); refresh the sidebar.</summary>
    public event Action? Changed;

    public ObservableCollection<ProjectConversationRow> Conversations { get; } = [];
    public ObservableCollection<ProjectFileRow> Files { get; } = [];
    public ObservableCollection<ProjectFileRow> Documents { get; } = [];
    public ObservableCollection<ProjectMemoryRow> Memory { get; } = [];
    public ObservableCollection<ProjectMemberRow> Members { get; } = [];
    public ObservableCollection<KeepAccessRow> KeepRows { get; } = [];
    public ObservableCollection<string> AddablePeople { get; } = [];

    [ObservableProperty] private bool _isLoading = true;
    [ObservableProperty] private bool _notFound;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _subtitle = string.Empty;
    [ObservableProperty] private bool _isPrivate;
    [ObservableProperty] private bool _isArchived;
    [ObservableProperty] private bool _isPinned;
    [ObservableProperty] private string _status = string.Empty;
    [ObservableProperty] private string _dialogError = string.Empty;

    // tabs: conversations | artifacts | documents | memory | files | settings
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConversationsTab), nameof(IsArtifactsTab), nameof(IsDocumentsTab), nameof(IsMemoryTab), nameof(IsFilesTab), nameof(IsSettingsTab))]
    private string _tab = "conversations";

    public bool IsConversationsTab => Tab == "conversations";
    public bool IsArtifactsTab => Tab == "artifacts";
    public bool IsDocumentsTab => Tab == "documents";
    public bool IsMemoryTab => Tab == "memory";
    public bool IsFilesTab => Tab == "files";
    public bool IsSettingsTab => Tab == "settings";

    public string ConversationsLabel => $"Sessions ({Conversations.Count})";
    public string ArtifactsLabel => $"Artifacts ({Files.Count})";
    public string DocumentsLabel => $"Documents ({Documents.Count})";
    public string MemoryLabel => $"Memory ({Memory.Count})";

    // settings form
    [ObservableProperty] private string _editName = string.Empty;
    [ObservableProperty] private string _editDescription = string.Empty;
    [ObservableProperty] private string? _addPerson;
    [ObservableProperty] private bool _isLead;
    [ObservableProperty] private bool _canManage;
    [ObservableProperty] private string _visibilityText = string.Empty;
    [ObservableProperty] private string _visibilityNote = string.Empty;

    /// <summary>The project's folders on disk.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolders))]
    private FolderListViewModel? _folders;

    public bool HasFolders => Folders is not null;

    // Team -> Private confirm
    [ObservableProperty] private bool _isConfirmPrivateOpen;

    // delete warning
    [ObservableProperty] private bool _isConfirmDeleteOpen;
    [ObservableProperty] private string _deleteText = string.Empty;

    public string VisibilityLabel => IsPrivate ? "Private" : "Team";
    public bool HasConversations => Conversations.Count > 0;
    public bool HasFiles => Files.Count > 0;
    public bool HasDocuments => Documents.Count > 0;
    public bool HasMemory => Memory.Count > 0;
    public bool HasMembers => Members.Count > 0;

    public string VisibilityTeamClass => IsPrivate ? string.Empty : "on";
    public string VisibilityPrivateClass => IsPrivate ? "on" : string.Empty;
    public string ArchiveButtonText => IsArchived ? "Restore" : "Archive";
    public string PinButtonText => IsPinned ? "Unpin" : "Pin";

    private IReadOnlyList<string> LosingAccess => ProjectAccessRules.UsersWhoLoseAccess(
        _wsMembers.Select(m => m.UserId).ToList(), _memberRecords, KeepRows.Where(k => k.Keep).Select(k => k.UserId).ToHashSet(StringComparer.Ordinal),
        _wsMembers.Where(m => m.IsAdmin).Select(m => m.UserId).ToList());

    public string LosingAccessText
    {
        get
        {
            var losing = LosingAccess;
            return losing.Count == 0
                ? "Nobody loses access."
                : $"{losing.Count} {(losing.Count == 1 ? "person" : "people")} will lose access: " +
                  string.Join(", ", losing.Select(id => _wsMembers.FirstOrDefault(m => m.UserId == id)?.Email ?? id));
        }
    }

    private async Task<string> EmailAsync(string userId)
    {
        string? email = null;
        try { email = (await _users.GetAsync(userId).ConfigureAwait(false))?.Email; }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* not ours to look up: the id is the email */ }
        return await PersonNames.LabelAsync(userId, email).ConfigureAwait(false);
    }

    private static string Short(string label) => PersonName.FromLabel(label);

    private static string Ago(DateTimeOffset t)
    {
        var d = DateTimeOffset.UtcNow - t.ToUniversalTime();
        return d.TotalMinutes < 1 ? "just now"
            : d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes} min ago"
            : d.TotalHours < 24 ? $"{(int)d.TotalHours} h ago"
            : d.TotalDays < 2 ? "yesterday"
            : d.TotalDays < 30 ? $"{(int)d.TotalDays} d ago"
            : t.LocalDateTime.ToString("d", CultureInfo.CurrentCulture);
    }

    private static string FormatSize(long bytes) =>
        bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes / 1024.0 / 1024.0:0.#} MB";

    // ── loading ─────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            await App.RuntimeReady.Task.ConfigureAwait(false);
            var project = await _projects.GetAsync(_projectId).ConfigureAwait(false);
            if (project is null || (!_principal.IsAdmin && !await _projects.HasAccessAsync(_projectId, Me).ConfigureAwait(false)))
            {
                await UiAsync(() => { NotFound = true; IsLoading = false; });
                return;
            }
            _project = project;
            var role = await _workspaces.GetMemberRoleAsync(project.WorkspaceId, Me).ConfigureAwait(false);
            var isWsManager = _principal.IsAdmin || role is WorkspaceRole.Owner or WorkspaceRole.Admin;

            _memberRecords = (await _projects.ListMembersAsync(_projectId).ConfigureAwait(false)).ToList();
            var memberRows = new List<ProjectMemberRow>();
            foreach (var m in _memberRecords)
                memberRows.Add(new ProjectMemberRow(m.UserId, await EmailAsync(m.UserId).ConfigureAwait(false), m.Role, m.JoinedAt, m.UserId == Me));
            var ws = new List<WsMember>();
            foreach (var m in await _workspaces.ListMembersAsync(project.WorkspaceId).ConfigureAwait(false))
                ws.Add(new WsMember(m.UserId, await EmailAsync(m.UserId).ConfigureAwait(false), m.Role is WorkspaceRole.Owner or WorkspaceRole.Admin));
            _wsMembers = ws.OrderBy(w => w.Email, StringComparer.OrdinalIgnoreCase).ToList();

            var folders = (await SessionSidebarService.From(App.Services).LoadAsync(Me).ConfigureAwait(false)).Folders;
            var all = await _sessions.ListWithTitlesAsync(ownerUserId: null).ConfigureAwait(false);
            var convs = new List<ProjectConversationRow>();
            foreach (var s in all.Where(s => s.ProjectId == _projectId && !SessionLabels.IsSystemSession(s.SessionId)))
            {
                var mine = string.Equals(s.OwnerUserId, Me, StringComparison.Ordinal);
                if (!mine && s.IsPrivate) continue; // teammates' Private conversations never show
                var where = mine && s.FolderId is not null ? SessionFolderTree.PathOf(folders, s.FolderId) : null;
                convs.Add(new ProjectConversationRow(s.SessionId, SessionFolderTree.DisplayTitle(s), mine,
                    mine ? "You" : s.OwnerUserId is { } owner ? Short(await PersonNames.LabelAsync(owner).ConfigureAwait(false)) : "teammate", s.IsPrivate, string.IsNullOrEmpty(where) ? "—" : where, Ago(s.UpdatedAt), s.UpdatedAt,
                    SessionKindDisplay.Icon(s.Kind), SessionKindDisplay.Label(s.Kind),
                    s.RunStatus is { Length: > 0 } rs ? SessionKindDisplay.StatusLabel(rs) : string.Empty));
            }
            var files = await ProjectArtifacts.ListAsync(_artifacts, project, _workspaces).ConfigureAwait(false);
            var memory = (await _projects.GetMemoryAsync(_projectId, viewerUserId: App.SovrantUserId).ConfigureAwait(false)).Where(m => m.ProjectId == _projectId).ToList();
            var pinned = (await SessionSidebarService.From(App.Services).LoadPinnedAsync(Me).ConfigureAwait(false)).Contains(_projectId);

            await UiAsync(() =>
            {
                Name = project.Name;
                EditName = project.Name;
                EditDescription = project.Description ?? string.Empty;
                IsPrivate = project.Visibility == ProjectVisibility.Private;
                IsArchived = project.ArchivedAt is not null;
                IsPinned = pinned;
                IsLead = ProjectAccessRules.IsLead(_memberRecords, Me);
                CanManage = isWsManager || IsLead;
                Folders = FolderListViewModel.ForProject(_projectId, project.Name, IsLead);
                Fill(Members, memberRows.OrderBy(r => r.Role).ThenBy(r => r.Email, StringComparer.OrdinalIgnoreCase));
                Fill(Conversations, convs.OrderByDescending(c => c.UpdatedAt));
                Fill(Files, files.Select(ToFileRow));
                Fill(Documents, files.Where(f => ProjectArtifacts.IsDocument(f.Entry.RelativePath)).Select(ToFileRow));
                Fill(Memory, memory.Select(m => new ProjectMemoryRow(m.Content, m.Layer, Ago(m.UpdatedAt))));
                Fill(AddablePeople, _wsMembers.Where(w => _memberRecords.All(m => m.UserId != w.UserId)).Select(w => w.Email));

                var yours = convs.Count(c => c.Mine);
                var lead = memberRows.FirstOrDefault(m => m.Role == ProjectRole.Lead)?.Email;
                Subtitle = $"{(lead is null ? "No Lead yet" : $"Lead {Short(lead)}")} · {convs.Count} conversation{(convs.Count == 1 ? "" : "s")} ({yours} yours)" +
                           (convs.Count == 0 ? " · no activity yet" : $" · last activity {Ago(convs.Max(c => c.UpdatedAt))}");
                VisibilityText = (IsPrivate ? "Only its members and workspace admins." : "Everyone in the workspace.") + " Conversations keep their own Private flag either way.";
                VisibilityNote = !memberRows.Any(m => m.Role == ProjectRole.Lead)
                    ? (isWsManager ? "This project has no Lead yet. Appoint one before changing who can open it." : "This project has no Lead yet. A workspace admin needs to appoint one first.")
                    : IsLead ? (IsPrivate ? "Switching back to Team is always allowed." : "Switching to Private asks who keeps access first.")
                    : $"Only the project's Lead ({Short(lead ?? "the Lead")}) can change this.";
                NotifyDerived();
                NotFound = false;
                IsLoading = false;
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await UiAsync(() => { Status = $"Couldn't load the project: {ex.Message}"; IsLoading = false; });
        }
    }

    private static ProjectFileRow ToFileRow((ArtifactScope Scope, ArtifactEntry Entry) file) =>
        new(file.Entry.RelativePath, file.Entry.RunId ?? "—", FormatSize(file.Entry.SizeBytes), Ago(file.Entry.LastModified))
        {
            Scope = file.Scope with { RunId = file.Entry.RunId },
        };

    /// <summary>A file's bytes, for Add to Library.</summary>
    public async Task<byte[]> ReadFileAsync(ProjectFileRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var scope = row.Scope ?? throw new InvalidOperationException("The file has no place in the artifact store.");
        var handle = await _artifacts.CreateRunScopeAsync(scope);
        var path = row.Path.StartsWith(scope.RunId + "/", StringComparison.Ordinal) ? row.Path[(scope.RunId!.Length + 1)..] : row.Path;
        await using var stream = await _artifacts.ReadAsync(handle, path);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    private static void Fill<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var i in items) target.Add(i);
    }

    private static Task UiAsync(Action a) => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(a).GetTask();

    private void NotifyDerived()
    {
        OnPropertyChanged(nameof(VisibilityLabel));
        OnPropertyChanged(nameof(HasConversations));
        OnPropertyChanged(nameof(HasFiles));
        OnPropertyChanged(nameof(HasDocuments));
        OnPropertyChanged(nameof(HasMemory));
        OnPropertyChanged(nameof(HasMembers));
        OnPropertyChanged(nameof(ConversationsLabel));
        OnPropertyChanged(nameof(ArtifactsLabel));
        OnPropertyChanged(nameof(DocumentsLabel));
        OnPropertyChanged(nameof(MemoryLabel));
        OnPropertyChanged(nameof(VisibilityTeamClass));
        OnPropertyChanged(nameof(VisibilityPrivateClass));
        OnPropertyChanged(nameof(ArchiveButtonText));
        OnPropertyChanged(nameof(PinButtonText));
    }

    // ── commands ────────────────────────────────────────────────────────────

    [RelayCommand]
    private void SelectTab(string tab)
    {
        Tab = tab;
        Status = string.Empty;
        // Listed each time the tab is opened, so it shows what is on disk now.
        if (IsFilesTab && CodeFiles is { } files)
            _ = files.LoadAsync();
    }

    [RelayCommand] private void NewConversation() => NewConversationRequested?.Invoke();

    [RelayCommand] private void OpenConversation(ProjectConversationRow row) { if (row.Mine) OpenConversationRequested?.Invoke(row.SessionId); }

    [RelayCommand]
    private async Task TogglePinAsync()
    {
        await SessionSidebarService.From(App.Services).SetPinnedAsync(Me, _projectId, !IsPinned).ConfigureAwait(false);
        await UiAsync(() => { IsPinned = !IsPinned; NotifyDerived(); Changed?.Invoke(); });
    }

    private async Task GuardAsync(Func<Task> action)
    {
        Status = string.Empty;
        try { await action().ConfigureAwait(false); }
        catch (ProjectException ex) { await UiAsync(() => Status = ex.Message); }
        catch (Exception ex) when (ex is not OperationCanceledException) { await UiAsync(() => Status = $"That didn't work: {ex.Message}"); }
    }

    [RelayCommand]
    private Task SaveGeneralAsync() => GuardAsync(async () =>
    {
        var updated = await _projects.UpdateAsync(_projectId, name: EditName.Trim(), description: EditDescription.Trim()).ConfigureAwait(false);
        await LoadAsync().ConfigureAwait(false);
        await UiAsync(() => { Status = updated is null ? "That project no longer exists." : "Saved."; Changed?.Invoke(); });
    });

    [RelayCommand]
    private Task SwitchToTeamAsync() => GuardAsync(async () =>
    {
        if (!IsPrivate) return;
        await _projects.SetVisibilityAsync(_projectId, Me, ProjectVisibility.Team).ConfigureAwait(false);
        await LoadAsync().ConfigureAwait(false);
        await UiAsync(() => { Status = "This project is now open to everyone in the workspace."; Changed?.Invoke(); });
    });

    /// <summary>Opens the Team → Private confirm. Starts from who is on the project now: nobody is added silently.</summary>
    [RelayCommand]
    private void OpenPrivateDialog()
    {
        if (IsPrivate || !IsLead) return;
        DialogError = string.Empty;
        KeepRows.Clear();
        foreach (var w in _wsMembers)
        {
            var row = new KeepAccessRow(w.UserId, w.Email, w.IsAdmin, _memberRecords.Any(m => m.UserId == w.UserId) || w.IsAdmin);
            row.PropertyChanged += (_, _) => OnPropertyChanged(nameof(LosingAccessText));
            KeepRows.Add(row);
        }
        OnPropertyChanged(nameof(LosingAccessText));
        IsConfirmPrivateOpen = true;
    }

    [RelayCommand] private void ClosePrivateDialog() => IsConfirmPrivateOpen = false;

    [RelayCommand]
    private Task MakePrivateAsync() => GuardAsync(async () =>
    {
        try
        {
            var keep = KeepRows.Where(k => k.Keep && !k.IsAdmin).Select(k => k.UserId).ToList();
            await _projects.SetVisibilityAsync(_projectId, Me, ProjectVisibility.Private, keep).ConfigureAwait(false);
        }
        catch (ProjectException ex)
        {
            await UiAsync(() => DialogError = ex.Message);
            return;
        }
        await LoadAsync().ConfigureAwait(false);
        await UiAsync(() => { IsConfirmPrivateOpen = false; Status = "This project is now Private."; Changed?.Invoke(); });
    });

    [RelayCommand]
    private Task AddMemberAsync() => GuardAsync(async () =>
    {
        var person = _wsMembers.FirstOrDefault(w => w.Email == AddPerson);
        if (person is null) return;
        var ok = await _projects.AddMemberAsync(_projectId, person.UserId, ProjectRole.Contributor).ConfigureAwait(false);
        await LoadAsync().ConfigureAwait(false);
        await UiAsync(() => { AddPerson = null; Status = ok ? "Member added." : "Couldn't add that person. They must be in the workspace."; });
    });

    [RelayCommand]
    private Task MakeLeadAsync(ProjectMemberRow row) => GuardAsync(async () =>
    {
        await _projects.AppointLeadAsync(_projectId, row.UserId).ConfigureAwait(false);
        await LoadAsync().ConfigureAwait(false);
        await UiAsync(() => Status = "Lead appointed.");
    });

    [RelayCommand]
    private Task RemoveMemberAsync(ProjectMemberRow row) => GuardAsync(async () =>
    {
        await _projects.RemoveMemberAsync(_projectId, row.UserId).ConfigureAwait(false);
        await LoadAsync().ConfigureAwait(false);
        await UiAsync(() => Status = $"Removed {row.Email}.");
    });

    [RelayCommand]
    private Task ToggleArchiveAsync() => GuardAsync(async () =>
    {
        if (IsArchived) await _projects.UnarchiveAsync(_projectId).ConfigureAwait(false);
        else await _projects.ArchiveAsync(_projectId).ConfigureAwait(false);
        await LoadAsync().ConfigureAwait(false);
        await UiAsync(() => Changed?.Invoke());
    });

    /// <summary>"Delete project…" - works out and shows exactly what will be removed before anything is deleted.</summary>
    [RelayCommand]
    private async Task OpenDeleteAsync()
    {
        DialogError = string.Empty;
        DeleteText = "Working out what would be removed…";
        IsConfirmDeleteOpen = true;
        try
        {
            var impact = await _projects.GetDeleteImpactAsync(_projectId, Me).ConfigureAwait(false);
            var counts = _project is null ? new ProjectArtifactCounts(0, 0) : await ProjectArtifacts.CountAsync(_artifacts, _project, _workspaces).ConfigureAwait(false);
            await UiAsync(() => DeleteText = impact is null ? "That project no longer exists." : DescribeImpact(impact, counts));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await UiAsync(() => DialogError = $"Couldn't work out what would be removed: {ex.Message}");
        }
    }

    /// <summary>The plain-language warning shown before a delete. Conversations are never deleted: they move to "No project".</summary>
    public static string DescribeImpact(ProjectDeleteImpact impact, ProjectArtifactCounts counts)
    {
        ArgumentNullException.ThrowIfNull(impact);
        ArgumentNullException.ThrowIfNull(counts);
        var others = impact.ConversationsOfOthers > 0 ? $" ({impact.ConversationsOfOthers} belong to other people)" : string.Empty;
        return $"{impact.Conversations} conversation{(impact.Conversations == 1 ? "" : "s")}{others} move to “No project” and are not deleted.\n" +
               $"Removed with the project: {impact.Folders} folder{(impact.Folders == 1 ? "" : "s")}, {impact.Members} member{(impact.Members == 1 ? "" : "s")}, " +
               $"{impact.MemoryEntries} memory note{(impact.MemoryEntries == 1 ? "" : "s")}, {counts.Artifacts} artifact{(counts.Artifacts == 1 ? "" : "s")} " +
               $"({counts.Documents} of them document{(counts.Documents == 1 ? "" : "s")}).";
    }

    [RelayCommand] private void CloseDeleteDialog() => IsConfirmDeleteOpen = false;

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        DialogError = string.Empty;
        try
        {
            if (!await _projects.DeleteAsync(_projectId).ConfigureAwait(false))
            {
                await UiAsync(() => DialogError = "That project no longer exists.");
                return;
            }
            if (_project is not null)
                await ProjectArtifacts.DeleteAsync(_artifacts, _project, _workspaces).ConfigureAwait(false);
            await UiAsync(() => { IsConfirmDeleteOpen = false; Deleted?.Invoke(); });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await UiAsync(() => DialogError = $"Couldn't delete the project: {ex.Message}");
        }
    }
}

public sealed record ProjectConversationRow(string SessionId, string Title, bool Mine, string Who, bool IsPrivate, string Folder, string Updated, DateTimeOffset UpdatedAt,
    string KindIcon, string KindLabel, string RunStatus)
{
    /// <summary>"Agent run · Done" for a run, "Chat" for a chat.</summary>
    public string Type => RunStatus.Length > 0 ? $"{KindLabel} · {RunStatus}" : KindLabel;
    public string Visibility => IsPrivate ? "Private" : "Shared";
    public string Action => Mine ? "Open" : $"Shared by {Who}";
}

public sealed record ProjectFileRow(string Path, string Run, string Size, string Updated)
{
    /// <summary>Where the file is in the artifact store, needed to read it for Add to Library.</summary>
    public ArtifactScope? Scope { get; init; }

    public bool CanAddToLibrary => Scope?.RunId is not null && Views.Dialogs.AddToLibraryWindow.Supports(Path);
}

public sealed record ProjectMemoryRow(string Content, string Layer, string Updated);

public sealed record ProjectMemberRow(string UserId, string Email, ProjectRole Role, DateTimeOffset JoinedAt, bool IsMe)
{
    public string Person => IsMe ? $"{Email} (you)" : Email;
    public string RoleText => Role == ProjectRole.Lead ? "Lead" : Role.ToString();
    public bool CanMakeLead => Role != ProjectRole.Lead;
}

/// <summary>One person in the Team → Private confirm: tick to keep their access. Workspace admins always keep it.</summary>
public sealed partial class KeepAccessRow(string userId, string email, bool isAdmin, bool keep) : ViewModelBase
{
    public string UserId { get; } = userId;
    public string Email { get; } = email;
    public bool IsAdmin { get; } = isAdmin;
    public string Note => IsAdmin ? "Workspace admin: always keeps access" : string.Empty;
    public bool CanToggle => !IsAdmin;

    [ObservableProperty]
    private bool _keep = keep;
}
