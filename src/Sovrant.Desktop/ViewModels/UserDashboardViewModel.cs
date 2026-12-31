using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.UserDashboard;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Home (Phases 98, 141, 142, 154): the Overview guide with its at-a-glance counts, and the Activity tab, which embeds the
/// shared session list (<see cref="Activity"/>). The counts come from <see cref="UserDashboardAggregator"/>, polled every 30 s.
/// </summary>
public sealed partial class UserDashboardViewModel : ViewModelBase, IDisposable
{
    private readonly UserDashboardAggregator _aggregator;
    private readonly IPrincipalAccessor _principal;
    private readonly System.Timers.Timer _timer;
    private bool _disposed;
    private readonly IUserPreferenceStore? _prefs;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private int _ownWorkflows;
    [ObservableProperty] private int _ownTeamRuns;
    [ObservableProperty] private int _ownAgentRuns;
    [ObservableProperty] private int _ownSessions;
    [ObservableProperty] private int _othersPublicRows;
    [ObservableProperty] private int _claws;
    [ObservableProperty] private string _lastRefreshed = string.Empty;

    public UserDashboardViewModel(
        UserDashboardAggregator aggregator,
        IPrincipalAccessor principal,
        HomeGuideViewModel guide,
        HistoryViewModel activity,
        IUserPreferenceStore? prefs = null,
        Sovrant.Runtime.Metrics.IUsageReports? usage = null)
    {
        Usage = new UsageViewModel(usage, App.SovrantUserId);
        _prefs = prefs;
        Guide = guide;
        Activity = activity;
        _aggregator = aggregator;
        _principal = principal;
        _ = LoadAsync();
        _timer = new System.Timers.Timer(30000);
        _timer.Elapsed += async (_, _) =>
        {
            await LoadAsync();
            if (IsActivity) Activity.Reload(); // live run statuses on the Activity tab
        };
        _timer.AutoReset = true;
        _timer.Start();
    }

    /// <summary>Phase 154 — the Activity tab's list (search, chips, filters, paging; Mine / Everyone's public).</summary>
    public HistoryViewModel Activity { get; }

    /// <summary>Phase 141 — Home's greeting, Get started checklist and What Sovrant can do.</summary>
    public HomeGuideViewModel Guide { get; }

    /// <summary>Phase 142 — Overview (the guide) or Activity (the report). Home always opens on Overview.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActivity))]
    private bool _isOverview = true;

    /// <summary>Phase 150 — the third tab: the person's own usage.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActivity))]
    private bool _isUsage;

    public bool IsActivity => !IsOverview && !IsUsage;

    public UsageViewModel Usage { get; }

    /// <summary>Phase 142 — Overview's at-a-glance pills.</summary>
    public ObservableCollection<GlanceItem> Glance { get; } = [];

    [RelayCommand] private void ShowOverview() { IsUsage = false; IsOverview = true; }
    [RelayCommand] private void ShowActivity() { IsUsage = false; IsOverview = false; Activity.Reload(); }
    [RelayCommand] private Task ShowUsageAsync() { IsOverview = false; IsUsage = true; return Usage.LoadAsync(); }

    private void RefreshGlance()
    {
        Glance.Clear();
        Glance.Add(new GlanceItem(OwnWorkflows, Plural("workflow", OwnWorkflows)));
        Glance.Add(new GlanceItem(OwnTeamRuns, Plural("team run", OwnTeamRuns)));
        Glance.Add(new GlanceItem(OwnAgentRuns, Plural("agent run", OwnAgentRuns)));
        Glance.Add(new GlanceItem(OwnSessions, Plural("session", OwnSessions)));
        Glance.Add(new GlanceItem(OthersPublicRows, "shared"));
        Glance.Add(new GlanceItem(Claws, Plural("claw", Claws)));
    }

    private static string Plural(string word, int n) => n == 1 ? word : word + "s";

    private async Task LoadGuideAsync(string userId)
    {
        var email = (_principal as Sovrant.Desktop.Auth.DesktopPrincipalAccessor)?.Email ?? userId;
        var workspaceId = (_principal as Sovrant.Desktop.Auth.DesktopPrincipalAccessor)?.WorkspaceId;
        var name = _prefs is null ? PersonName.FromLabel(email) : await PersonName.GetAsync(_prefs, userId, email).ConfigureAwait(false);
        await Dispatcher.UIThread.InvokeAsync(() => Guide.LoadAsync(userId, name,
            _principal.IsAdmin, workspaceId));
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        Activity.Reload();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var userId = _principal.UserId;
        if (string.IsNullOrEmpty(userId)) return;

        try
        {
            IsLoading = true;
            var state = await _aggregator.GetStateAsync(userId).ConfigureAwait(false);
            await LoadGuideAsync(userId).ConfigureAwait(false);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                OwnWorkflows = state.OwnWorkflows;
                OwnTeamRuns = state.OwnTeamRuns;
                OwnAgentRuns = state.OwnAgentRuns;
                OwnSessions = state.OwnSessions;
                OthersPublicRows = state.OthersPublicRows;
                Claws = state.Claws;
                RefreshGlance();
                LastRefreshed = state.GeneratedAt.LocalDateTime.ToString("MMM d, h:mm tt", CultureInfo.InvariantCulture);
                ErrorMessage = string.Empty;
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ErrorMessage = $"Failed to load dashboard: {ex.Message}";
            });
        }
        finally
        {
            IsLoading = false;
        }
    }


    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>Phase 142 — one at-a-glance pill on Home's Overview ("14 sessions").</summary>
public sealed record GlanceItem(int Value, string Label);
