using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Threading;
using Sovrant.Api.Ui;
using Sovrant.Desktop.Adapters;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Workspaces;
using Sovrant.Runtime.Paging;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 154 - the Home > Activity list (it replaced the separate History page): every chat, agent run, team run and workflow run
/// in one searchable, paged table. Search, filters and paging run in the store (<see cref="ISessionStore.PageHistoryAsync"/>), so
/// the total and the page always agree. "Mine" lists the signed-in person's own sessions; "Everyone's public" lists other people's
/// public sessions in their workspaces (<see cref="SessionSharedScope"/>), so a private session never shows for anyone else.
/// </summary>
public sealed partial class HistoryViewModel : ViewModelBase
{
    private readonly ISessionStore _sessions;
    private readonly IProjectService _projects;
    private readonly ActiveContextViewModel _activeContext;
    private readonly IWorkspaceService _workspaces;
    private readonly IAuditStore _audit;
    private Dictionary<string, string> _projectNames = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _names = new(StringComparer.Ordinal);
    private string? _projectsWorkspaceId;
    private int _loadVersion;
    private string _kind = string.Empty;

    public HistoryViewModel(ISessionStore sessions, IProjectService projects, ActiveContextViewModel activeContext, IWorkspaceService workspaces, IAuditStore audit)
    {
        _workspaces = workspaces;
        _audit = audit;
        _sessions = sessions;
        _projects = projects;
        _activeContext = activeContext;
        Paging = new GalleryPaging([25, 50, 100]) { Noun = "sessions" };
        Paging.Changed += (_, _) => _ = LoadAsync();

        foreach (var (key, label) in new[] { ("", "All"), (SessionKind.Chat, "Chats"), (SessionKind.Agent, "Agent runs"),
                     (SessionKind.Team, "Team runs"), (SessionKind.Swarm, "Swarm runs"), (SessionKind.Workflow, "Workflow runs") })
            Chips.Add(new GalleryChip(key, label) { IsSelected = key.Length == 0 });

        ScopeOptions.Add(new HistoryOption("mine", "Mine"));
        ScopeOptions.Add(new HistoryOption("shared", "Everyone's public"));
        _scope = ScopeOptions[0];
        StatusOptions.Add(new HistoryOption(string.Empty, "Any status"));
        foreach (var s in SessionRunStatus.All) StatusOptions.Add(new HistoryOption(s, SessionKindDisplay.StatusLabel(s)));
        ProjectOptions.Add(new HistoryOption(string.Empty, "All projects"));
        ProjectOptions.Add(new HistoryOption(SessionHistoryFilter.NoProject, "No project"));
        DateOptions.Add(new HistoryOption(string.Empty, "Any time"));
        DateOptions.Add(new HistoryOption("1", "Last 24 hours"));
        DateOptions.Add(new HistoryOption("7", "Last 7 days"));
        DateOptions.Add(new HistoryOption("30", "Last 30 days"));
        _status = StatusOptions[0];
        _project = ProjectOptions[0];
        _range = DateOptions[0];
        PersonOptions.Add(new HistoryOption(string.Empty, "Anyone"));
        _person = PersonOptions[0];
        _ = InitAsync();
    }

    private static string Me => App.SovrantUserId;

    /// <summary>Opens one of the person's sessions in Chat.</summary>
    public event Action<string>? OpenSessionRequested;

    /// <summary>Asks the shell to open the Move dialog (project and folder picker) for a session.</summary>
    public event Action<HistoryRow>? MoveRequested;

    public GalleryPaging Paging { get; }
    public ObservableCollection<GalleryChip> Chips { get; } = [];
    public ObservableCollection<HistoryRow> Rows { get; } = [];
    public ObservableCollection<HistoryOption> ScopeOptions { get; } = [];
    public ObservableCollection<HistoryOption> StatusOptions { get; } = [];
    public ObservableCollection<HistoryOption> ProjectOptions { get; } = [];
    public ObservableCollection<HistoryOption> DateOptions { get; } = [];
    /// <summary>"Everyone's public" only: the people who have a shared session, after "Anyone".</summary>
    public ObservableCollection<HistoryOption> PersonOptions { get; } = [];

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private HistoryOption _scope;
    [ObservableProperty] private bool _showHelp;
    [ObservableProperty] private HistoryOption _status;
    [ObservableProperty] private HistoryOption _project;
    [ObservableProperty] private HistoryOption _range;
    [ObservableProperty] private HistoryOption _person;
    [ObservableProperty] private string _subtitle = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _isLoading = true;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private string _emptyText = "No sessions yet";

    private bool Filtering => _kind.Length > 0 || Status.Key.Length > 0 || Project.Key.Length > 0 || Range.Key.Length > 0
                              || (IsShared && Person.Key.Length > 0) || !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>True while listing other people's public sessions: the Owner column shows and the row actions go.</summary>
    public bool IsShared => Scope.Key == "shared";
    public bool IsMine => !IsShared;
    public string HelpToggleLabel => ShowHelp ? "Hide guide" : "What are these?";
    partial void OnShowHelpChanged(bool value) => OnPropertyChanged(nameof(HelpToggleLabel));

    [RelayCommand] private void ToggleHelp() => ShowHelp = !ShowHelp;

    partial void OnScopeChanged(HistoryOption value)
    {
        OnPropertyChanged(nameof(IsShared));
        OnPropertyChanged(nameof(IsMine));
        _kind = string.Empty;
        foreach (var c in Chips) c.IsSelected = c.Key.Length == 0;
        Person = PersonOptions[0];
        ResetAndLoad();
    }

    partial void OnPersonChanged(HistoryOption value)
    {
        if (value is not null) ResetAndLoad();
    }

    partial void OnSearchTextChanged(string value) => ResetAndLoad();
    partial void OnStatusChanged(HistoryOption value) => ResetAndLoad();
    partial void OnProjectChanged(HistoryOption value) => ResetAndLoad();
    partial void OnRangeChanged(HistoryOption value) => ResetAndLoad();

    private void ResetAndLoad()
    {
        Paging.Page = 1;
        _ = LoadAsync();
    }

    [RelayCommand]
    private void SelectChip(GalleryChip chip)
    {
        if (chip is null) return;
        _kind = chip.Key;
        foreach (var c in Chips) c.IsSelected = c.Key == chip.Key;
        ResetAndLoad();
    }

    [RelayCommand]
    private void Open(HistoryRow row) { if (row is not null) OpenSessionRequested?.Invoke(row.SessionId); }

    [RelayCommand]
    private void Move(HistoryRow row) { if (row is not null) MoveRequested?.Invoke(row); }

    /// <summary>
    /// Phase 154 - set by the host to show its "Delete this conversation?" dialog (heading, message, then the action to run on confirm).
    /// Without a host the delete goes straight through, as it did before.
    /// </summary>
    public Action<string, string, Func<Task>>? ConfirmDelete { get; set; }

    [RelayCommand]
    private async Task DeleteAsync(HistoryRow row)
    {
        if (row is null) return;
        if (ConfirmDelete is { } ask)
        {
            ask($"Delete “{row.Title}”?", "This conversation and its messages will be deleted. It can't be undone.", () => DeleteNowAsync(row));
            return;
        }
        await DeleteNowAsync(row).ConfigureAwait(false);
    }

    private async Task DeleteNowAsync(HistoryRow row)
    {
        try
        {
            await _sessions.DeleteAsync(row.SessionId, ownerUserId: Me).ConfigureAwait(false);
            if (Rows.Count == 1 && Paging.Page > 1) Paging.Page--;
            await LoadAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => ErrorMessage = $"Couldn't delete that session: {ex.Message}");
        }
    }

    /// <summary>Make one of the person's own chats public or private again (runs set theirs on their own page).</summary>
    [RelayCommand]
    private async Task TogglePrivacyAsync(HistoryRow row)
    {
        if (row is null || !row.CanTogglePrivacy) return;
        try
        {
            var now = !row.IsPrivate;
            await _sessions.UpdatePrivacyAsync(row.SessionId, Me, now).ConfigureAwait(false);
            await _audit.LogPrivacyChangeAsync(Me, "session", row.SessionId, now).ConfigureAwait(false);
            await LoadAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => ErrorMessage = $"Couldn't change privacy: {ex.Message}");
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <summary>
    /// Selects a kind chip (a <see cref="SessionKind"/> value, or empty for All) and goes back to page 1, without loading;
    /// the caller reloads. Used when the rail's "All activity" link opens the list already narrowed (Agents mode: agent runs).
    /// </summary>
    public void ShowKind(string kind)
    {
        _kind = kind;
        foreach (var c in Chips) c.IsSelected = c.Key == kind;
        Paging.Page = 1;
    }

    /// <summary>Reload the current page, e.g. after a session was moved elsewhere in the app.</summary>
    public void Reload() => _ = LoadAsync();

    private async Task InitAsync() => await LoadAsync().ConfigureAwait(false);

    /// <summary>
    /// Loads the project names (for the Project column and filter) whenever the active workspace is known and differs from the one
    /// last loaded. The list lives on Home for the whole session, so it is created before the workspace is chosen and again when it changes.
    /// </summary>
    private async Task EnsureProjectsAsync()
    {
        var workspaceId = _activeContext.ActiveWorkspaceId;
        if (string.IsNullOrEmpty(workspaceId) || string.Equals(workspaceId, _projectsWorkspaceId, StringComparison.Ordinal)) return;
        try
        {
            var list = (await _projects.ListVisibleAsync(workspaceId, Me).ConfigureAwait(false))
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            _projectNames = list.ToDictionary(p => p.ProjectId, p => p.Name);
            _projectsWorkspaceId = workspaceId;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                while (ProjectOptions.Count > 2) ProjectOptions.RemoveAt(ProjectOptions.Count - 1);
                foreach (var p in list) ProjectOptions.Add(new HistoryOption(p.ProjectId, p.Name));
            });
        }
        catch (Exception ex) when (ex is NotSupportedException or ProjectException) { /* the list still works without names */ }
    }

    private async Task LoadAsync()
    {
        var version = Interlocked.Increment(ref _loadVersion);
        try
        {
            await App.RuntimeReady.Task.ConfigureAwait(false);
            await Task.Delay(150).ConfigureAwait(false); // a burst of typing is one search
            if (version != _loadVersion) return;
            await EnsureProjectsAsync().ConfigureAwait(false);
            var query = SearchText;
            var status = Status.Key;
            var project = Project.Key;
            var range = Range.Key;
            var since = int.TryParse(range, NumberStyles.None, CultureInfo.InvariantCulture, out var days)
                ? DateTimeOffset.UtcNow.AddDays(-days) : (DateTimeOffset?)null;
            var shared = Scope.Key == "shared";
            var person = shared ? Person.Key : string.Empty;
            var filter = new SessionHistoryFilter(
                Kind: _kind.Length == 0 ? null : _kind,
                Status: status.Length == 0 ? null : status,
                ProjectId: project.Length == 0 ? null : project,
                Since: since,
                Shared: shared ? new SessionSharedScope(Me, await WorkspaceIdsAsync().ConfigureAwait(false)) : null,
                PersonUserId: person.Length == 0 ? null : person);
            var result = await _sessions.PageHistoryAsync(filter, PageRequest.ForPage(Paging.Page, Paging.PageSize, query), shared ? null : Me).ConfigureAwait(false);
            if (version != _loadVersion) return;
            if (shared)
                foreach (var id in (result.Owners ?? []).Concat(result.Page.Items.Select(s => s.OwnerUserId).OfType<string>()).Distinct(StringComparer.Ordinal))
                    _names[id] = await PersonNames.LabelAsync(id).ConfigureAwait(false);
            var rows = result.Page.Items.Select(s => ToRow(s)).ToList();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (result.Owners is { } owners) SetPeople(owners);
                Rows.Clear();
                foreach (var r in rows) Rows.Add(r);
                Paging.Total = result.Page.Total;
                foreach (var c in Chips) c.Count = c.Key.Length == 0 ? result.KindCounts.Values.Sum() : result.KindCounts.GetValueOrDefault(c.Key);
                var all = result.KindCounts.Values.Sum();
                Subtitle = $"{all:N0} session{(all == 1 ? "" : "s")} across every project";
                IsEmpty = rows.Count == 0;
                EmptyText = Filtering ? "No sessions match. Try a different search or clear the filters." : shared ? "Nothing shared yet" : "No sessions yet";
                ErrorMessage = string.Empty;
                IsLoading = false;
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { ErrorMessage = $"Couldn't load history: {ex.Message}"; IsLoading = false; });
        }
    }

    /// <summary>Updates the Person choices in place: rebuilding the list would drop the combo box's selection.</summary>
    public void SetPeople(IReadOnlyList<string> owners)
    {
        for (var i = PersonOptions.Count - 1; i > 0; i--)
            if (PersonOptions[i] != Person && !owners.Contains(PersonOptions[i].Key, StringComparer.Ordinal)) PersonOptions.RemoveAt(i);
        foreach (var owner in owners)
            if (PersonOptions.All(o => o.Key != owner)) PersonOptions.Add(new HistoryOption(owner, _names.GetValueOrDefault(owner, owner)));
    }

    private async Task<IReadOnlyList<string>> WorkspaceIdsAsync()
    {
        try { return (await _workspaces.ListForUserAsync(Me).ConfigureAwait(false)).Select(w => w.WorkspaceId).ToList(); }
        catch (NotSupportedException) { return []; }
    }

    private HistoryRow ToRow(SessionListItem s) => new(
        s.SessionId,
        string.IsNullOrWhiteSpace(s.Title) ? SessionFolderTree.UntitledText : s.Title!,
        SessionKindDisplay.Icon(s.Kind), SessionKindDisplay.Label(s.Kind),
        s.ProjectId is not null && _projectNames.TryGetValue(s.ProjectId, out var n) ? n : "No project",
        s.RunStatus is { Length: > 0 } rs ? SessionKindDisplay.StatusLabel(rs) : "—",
        s.IsPrivate, When(s.UpdatedAt), s.ProjectId, s.FolderId,
        Owner: s.OwnerUserId is { } o ? _names.GetValueOrDefault(o, o) : "—", IsOwn: string.Equals(s.OwnerUserId, Me, StringComparison.Ordinal));

    private static string When(DateTimeOffset at)
    {
        var local = at.ToLocalTime();
        var today = DateTimeOffset.Now.Date;
        return local.Date == today ? $"Today {local.ToString("t", CultureInfo.CurrentCulture)}"
            : local.Date == today.AddDays(-1) ? "Yesterday"
            : local.ToString("MMM d", CultureInfo.CurrentCulture);
    }
}

/// <summary>One choice in a History filter drop-down.</summary>
public sealed record HistoryOption(string Key, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One row of the History table.</summary>
public sealed record HistoryRow(string SessionId, string Title, string Icon, string Kind, string Project, string Status, bool IsPrivate, string Updated, string? ProjectId = null, string? FolderId = null, string Owner = "", bool IsOwn = true)
{
    /// <summary>Only the person's own chats can be flipped here; a run's privacy is set on the run itself.</summary>
    public bool CanTogglePrivacy => IsOwn && Icon == IconNames.Chat;
    public string PrivacyText => IsPrivate ? "Make public" : "Make private";
}
