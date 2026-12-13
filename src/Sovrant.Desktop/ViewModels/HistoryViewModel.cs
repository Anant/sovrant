using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Threading;
using Sovrant.Api.Ui;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Paging;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 154 - History: every chat, agent run, team run and workflow run of the signed-in person in one searchable, paged
/// table. Search, filters and paging run in the store (<see cref="ISessionStore.PageHistoryAsync"/>), so the total and the
/// page always agree. Only the person's own sessions are listed, so a private session never shows for anyone else.
/// </summary>
public sealed partial class HistoryViewModel : ViewModelBase
{
    private readonly ISessionStore _sessions;
    private readonly IProjectService _projects;
    private readonly ActiveContextViewModel _activeContext;
    private Dictionary<string, string> _projectNames = [];
    private int _loadVersion;
    private string _kind = string.Empty;

    public HistoryViewModel(ISessionStore sessions, IProjectService projects, ActiveContextViewModel activeContext)
    {
        _sessions = sessions;
        _projects = projects;
        _activeContext = activeContext;
        Paging = new GalleryPaging([25, 50, 100]) { Noun = "sessions" };
        Paging.Changed += (_, _) => _ = LoadAsync();

        foreach (var (key, label) in new[] { ("", "All"), (SessionKind.Chat, "Chats"), (SessionKind.Agent, "Agent runs"),
                     (SessionKind.Team, "Team runs"), (SessionKind.Swarm, "Swarm runs"), (SessionKind.Workflow, "Workflow runs") })
            Chips.Add(new GalleryChip(key, label) { IsSelected = key.Length == 0 });

        StatusOptions.Add(new HistoryOption(string.Empty, "Any status"));
        foreach (var s in SessionRunStatus.All) StatusOptions.Add(new HistoryOption(s, StatusLabel(s)));
        ProjectOptions.Add(new HistoryOption(string.Empty, "All projects"));
        ProjectOptions.Add(new HistoryOption(SessionHistoryFilter.NoProject, "No project"));
        DateOptions.Add(new HistoryOption(string.Empty, "Any time"));
        DateOptions.Add(new HistoryOption("1", "Last 24 hours"));
        DateOptions.Add(new HistoryOption("7", "Last 7 days"));
        DateOptions.Add(new HistoryOption("30", "Last 30 days"));
        _status = StatusOptions[0];
        _project = ProjectOptions[0];
        _range = DateOptions[0];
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
    public ObservableCollection<HistoryOption> StatusOptions { get; } = [];
    public ObservableCollection<HistoryOption> ProjectOptions { get; } = [];
    public ObservableCollection<HistoryOption> DateOptions { get; } = [];

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private HistoryOption _status;
    [ObservableProperty] private HistoryOption _project;
    [ObservableProperty] private HistoryOption _range;
    [ObservableProperty] private string _subtitle = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _isLoading = true;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private string _emptyText = "No sessions yet";

    private bool Filtering => _kind.Length > 0 || Status.Key.Length > 0 || Project.Key.Length > 0 || Range.Key.Length > 0
                              || !string.IsNullOrWhiteSpace(SearchText);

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

    [RelayCommand]
    private async Task DeleteAsync(HistoryRow row)
    {
        if (row is null) return;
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

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <summary>Reload the current page, e.g. after a session was moved elsewhere in the app.</summary>
    public void Reload() => _ = LoadAsync();

    private async Task InitAsync()
    {
        try
        {
            await App.RuntimeReady.Task.ConfigureAwait(false);
            var workspaceId = _activeContext.ActiveWorkspaceId;
            if (!string.IsNullOrEmpty(workspaceId))
            {
                var list = (await _projects.ListVisibleAsync(workspaceId, Me).ConfigureAwait(false))
                    .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
                _projectNames = list.ToDictionary(p => p.ProjectId, p => p.Name);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (var p in list) ProjectOptions.Add(new HistoryOption(p.ProjectId, p.Name));
                });
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or ProjectException) { /* history still works without names */ }
        await LoadAsync().ConfigureAwait(false);
    }

    private async Task LoadAsync()
    {
        var version = Interlocked.Increment(ref _loadVersion);
        try
        {
            await App.RuntimeReady.Task.ConfigureAwait(false);
            await Task.Delay(150).ConfigureAwait(false); // a burst of typing is one search
            if (version != _loadVersion) return;
            var query = SearchText;
            var status = Status.Key;
            var project = Project.Key;
            var range = Range.Key;
            var since = int.TryParse(range, NumberStyles.None, CultureInfo.InvariantCulture, out var days)
                ? DateTimeOffset.UtcNow.AddDays(-days) : (DateTimeOffset?)null;
            var filter = new SessionHistoryFilter(
                Kind: _kind.Length == 0 ? null : _kind,
                Status: status.Length == 0 ? null : status,
                ProjectId: project.Length == 0 ? null : project,
                Since: since);
            var result = await _sessions.PageHistoryAsync(filter, PageRequest.ForPage(Paging.Page, Paging.PageSize, query), Me).ConfigureAwait(false);
            if (version != _loadVersion) return;
            var rows = result.Page.Items.Select(s => ToRow(s)).ToList();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                Rows.Clear();
                foreach (var r in rows) Rows.Add(r);
                Paging.Total = result.Page.Total;
                foreach (var c in Chips) c.Count = c.Key.Length == 0 ? result.KindCounts.Values.Sum() : result.KindCounts.GetValueOrDefault(c.Key);
                var all = result.KindCounts.Values.Sum();
                Subtitle = $"{all:N0} session{(all == 1 ? "" : "s")} across every project";
                IsEmpty = rows.Count == 0;
                EmptyText = Filtering ? "No sessions match. Try a different search or clear the filters." : "No sessions yet";
                ErrorMessage = string.Empty;
                IsLoading = false;
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { ErrorMessage = $"Couldn't load history: {ex.Message}"; IsLoading = false; });
        }
    }

    private HistoryRow ToRow(SessionListItem s) => new(
        s.SessionId,
        string.IsNullOrWhiteSpace(s.Title) ? SessionFolderTree.UntitledText : s.Title!,
        KindIcon(s.Kind), KindLabel(s.Kind),
        s.ProjectId is not null && _projectNames.TryGetValue(s.ProjectId, out var n) ? n : "No project",
        s.RunStatus is { Length: > 0 } rs ? StatusLabel(rs) : "—",
        s.IsPrivate, When(s.UpdatedAt), s.ProjectId, s.FolderId);

    public static string KindIcon(string kind) => kind switch
    {
        "agent" => IconNames.Agents,
        "team" or "swarm" => IconNames.Orchestration,
        "workflow" => IconNames.Workflow,
        _ => IconNames.Chat,
    };

    public static string KindLabel(string kind) => kind switch
    {
        "agent" => "Agent run",
        "team" => "Team run",
        "swarm" => "Swarm run",
        "workflow" => "Workflow run",
        "webhook" => "Webhook",
        _ => "Chat",
    };

    public static string StatusLabel(string s) => s switch
    {
        SessionRunStatus.Running => "Running",
        SessionRunStatus.Waiting => "Needs review",
        SessionRunStatus.Done => "Done",
        SessionRunStatus.Failed => "Failed",
        SessionRunStatus.Cancelled => "Cancelled",
        _ => s,
    };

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
public sealed record HistoryRow(string SessionId, string Title, string Icon, string Kind, string Project, string Status, bool IsPrivate, string Updated, string? ProjectId = null, string? FolderId = null);
