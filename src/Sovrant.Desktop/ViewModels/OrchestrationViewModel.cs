using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Agents.Models;
using Sovrant.Agents.Orchestration;
using Sovrant.Agents.Shared;
using Sovrant.Agents.Swarm;
using Sovrant.Agents.Teams;
using Sovrant.Agents.Templates;

namespace Sovrant.Desktop.ViewModels;

public partial class OrchestrationViewModel : ViewModelBase
{
    private readonly ITeamWorkbench _workbench;
    private readonly IAgentWorkbench _agents;
    private IReadOnlyList<AgentTemplate> _templates = [];
    private readonly ActiveContextViewModel _activeContext;

    /// <summary>Phase 154: where a run started here is filed (the project and folder you are working in).</summary>
    public string FilingText => _activeContext.FilingText;

    [ObservableProperty] private int _teamCount;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private TeamItemViewModel? _selectedTeam;
    [ObservableProperty] private bool _showSwarmConfig;

    // ── Create team ────────────────────────────────────────────────────────
    [ObservableProperty] private bool _isCreating;
    [ObservableProperty] private string _createName = string.Empty;
    [ObservableProperty] private string _createDescription = string.Empty;
    [ObservableProperty] private string _createRunModeName = nameof(TeamRunMode.Parallel);

    // ── Add member ─────────────────────────────────────────────────────────
    [ObservableProperty] private bool _isAddingMember;
    [ObservableProperty] private string _addMemberTemplate = string.Empty;
    [ObservableProperty] private string _addMemberName = string.Empty;
    [ObservableProperty] private string _addMemberRole = nameof(AgentRole.General);

    // ── Run ────────────────────────────────────────────────────────────────
    [ObservableProperty] private string _runGoal = string.Empty;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _runStatus = string.Empty;
    [ObservableProperty] private string _runOutput = string.Empty;

    public bool HasSelection => SelectedTeam is not null && !ShowSwarmConfig && !IsCreating;
    public bool HasNoSelection => SelectedTeam is null && !ShowSwarmConfig && !IsCreating;

    /// <summary>Every team (the page slices this).</summary>
    public ObservableCollection<TeamItemViewModel> Teams { get; } = [];

    /// <summary>The teams on the current page (after search and chip).</summary>
    public ObservableCollection<TeamItemViewModel> PageTeams { get; } = [];

    /// <summary>Phase 153 - All / Sequential / Parallel / Swarm chips with counts.</summary>
    public ObservableCollection<GalleryChip> Chips { get; } = [];

    public GalleryPaging Paging { get; } = new() { Noun = "teams" };

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private bool _isDrawerOpen;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private string _subtitle = string.Empty;

    /// <summary>Drawer tab for a team: 0 Overview, 1 Members, 2 Run.</summary>
    [ObservableProperty] private int _drawerTab;

    private string _category = "all";

    public bool IsOverviewTab => DrawerTab == 0;
    public bool IsMembersTab => DrawerTab == 1;
    public bool IsRunTab => DrawerTab == 2;

    /// <summary>True while the drawer shows a team (not the create form or the swarm defaults).</summary>
    public bool ShowsTeam => HasSelection;

    public string DrawerTitle => IsCreating ? "New team"
        : ShowSwarmConfig ? "Swarm defaults"
        : SelectedTeam?.Name ?? string.Empty;

    public string DrawerSubtitle => IsCreating ? "Pick a name and how the team runs"
        : ShowSwarmConfig ? "Inherited by new teams"
        : SelectedTeam is null ? string.Empty : $"{SelectedTeam.ModeLabel} - {SelectedTeam.Subtitle}";

    partial void OnDrawerTabChanged(int value)
    {
        OnPropertyChanged(nameof(IsOverviewTab));
        OnPropertyChanged(nameof(IsMembersTab));
        OnPropertyChanged(nameof(IsRunTab));
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter(resetPage: true);

    [RelayCommand]
    private void SelectTab(string tab) => DrawerTab = int.Parse(tab, System.Globalization.CultureInfo.InvariantCulture);

    [RelayCommand]
    private void SelectChip(GalleryChip chip)
    {
        if (chip is null) return;
        _category = chip.Key;
        foreach (var c in Chips) c.IsSelected = c.Key == chip.Key;
        ApplyFilter(resetPage: true);
    }

    [RelayCommand]
    private void CloseDrawer()
    {
        IsDrawerOpen = false;
        IsCreating = false;
        IsAddingMember = false;
        ShowSwarmConfig = false;
        SelectedTeam = null;
    }

    private void RaiseDrawerHeader()
    {
        OnPropertyChanged(nameof(DrawerTitle));
        OnPropertyChanged(nameof(DrawerSubtitle));
        OnPropertyChanged(nameof(ShowsTeam));
    }

    private void ApplyFilter(bool resetPage)
    {
        var q = SearchText.Trim();
        var matched = Teams.Where(t =>
            (_category == "all" || string.Equals(t.RunModeName, _category, StringComparison.OrdinalIgnoreCase))
            && (q.Length == 0
                || t.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || t.Description.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();

        Paging.SetTotal(matched.Count, resetPage);
        PageTeams.Clear();
        foreach (var t in Paging.Slice(matched)) PageTeams.Add(t);
        IsEmpty = matched.Count == 0;
    }
    public ObservableCollection<AgentTemplateOptionViewModel> TemplateOptions { get; } = [];

    public IReadOnlyList<string> RunModeOptions { get; } =
        [nameof(TeamRunMode.Sequential), nameof(TeamRunMode.Parallel), nameof(TeamRunMode.Swarm)];

    public IReadOnlyList<string> DecompositionModeOptions { get; } =
        [nameof(TeamDecompositionMode.Off), nameof(TeamDecompositionMode.RoleAware), nameof(TeamDecompositionMode.Open)];

    public IReadOnlyList<string> RoleOptions { get; } = Enum.GetNames<AgentRole>();

    [ObservableProperty] private bool _swarmEnabled;
    [ObservableProperty] private int _maxConcurrent;
    [ObservableProperty] private int _maxTokenBudget;
    [ObservableProperty] private int _maxRetries;
    [ObservableProperty] private bool _qualityGateEnabled;
    [ObservableProperty] private string _swarmPermissions = "ask";
    [ObservableProperty] private string _decomposerLevel = "High";
    [ObservableProperty] private string _workerLevel = "Standard";
    [ObservableProperty] private int _taskTimeoutSeconds = 300;

    public OrchestrationViewModel(
        ITeamWorkbench workbench,
        IAgentWorkbench agents,
        ActiveContextViewModel activeContext)
    {
        _workbench = workbench;
        _agents = agents;
        _activeContext = activeContext;
        _activeContext.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ActiveContextViewModel.FilingText)) OnPropertyChanged(nameof(FilingText)); };
        Paging.Changed += (_, _) => ApplyFilter(resetPage: false);
        _ = ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        await TryAsync(async () =>
        {
            _templates = await _agents.ListAsync().ConfigureAwait(true);
            LoadTemplateOptions();
            await LoadSwarmConfigAsync().ConfigureAwait(true);
        }).ConfigureAwait(true);
        await LoadAllAsync().ConfigureAwait(true);
    }

    /// <summary>Does something the server may refuse, and says why when it does.</summary>
    private async Task<bool> TryAsync(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(true);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            StatusMessage = ex.Message;
            return false;
        }
    }

    // ── Commands ───────────────────────────────────────────────────────────

    [RelayCommand]
    private Task Refresh() => ReloadAsync();

    [RelayCommand]
    private void SelectTeam(TeamItemViewModel team)
    {
        ShowSwarmConfig = false;
        IsCreating = false;
        IsAddingMember = false;
        RunGoal = string.Empty;
        RunStatus = string.Empty;
        RunOutput = string.Empty;
        SelectedTeam = team;
        DrawerTab = 0;
        IsDrawerOpen = team is not null;
    }

    [RelayCommand]
    private void ShowTeamView() => CloseDrawer();

    [RelayCommand]
    private void ShowDefaultsView()
    {
        ShowSwarmConfig = true;
        SelectedTeam = null;
        IsCreating = false;
        IsDrawerOpen = true;
    }

    // ── Create team ────────────────────────────────────────────────────────

    [RelayCommand]
    private void StartCreate()
    {
        IsCreating = true;
        ShowSwarmConfig = false;
        SelectedTeam = null;
        IsDrawerOpen = true;
        CreateName = string.Empty;
        CreateDescription = string.Empty;
        CreateRunModeName = nameof(TeamRunMode.Parallel);
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private void CancelCreate() => CloseDrawer();

    [RelayCommand]
    private async Task ConfirmCreateAsync()
    {
        var name = CreateName.Trim();
        if (string.IsNullOrEmpty(name)) return;

        if (!Enum.TryParse<TeamRunMode>(CreateRunModeName, out var runMode)) runMode = TeamRunMode.Parallel;

        var team = new TeamInfo(
            Id: $"team-{Guid.NewGuid():N}",
            WorkspaceId: _activeContext.ActiveWorkspaceId ?? string.Empty,
            ProjectId: string.IsNullOrEmpty(_activeContext.ActiveProjectId) ? null : _activeContext.ActiveProjectId,
            Name: name,
            Description: string.IsNullOrEmpty(CreateDescription) ? null : CreateDescription.Trim(),
            Origin: "ui",
            CreatedBy: App.SovrantUserId,
            CreatedAt: DateTimeOffset.UtcNow)
        {
            RunMode = runMode,
        };

        if (!await TryAsync(async () => team = await _workbench.CreateAsync(team).ConfigureAwait(true)).ConfigureAwait(true)) return;
        IsCreating = false;
        StatusMessage = $"Created team '{name}'.";
        await LoadAllAsync().ConfigureAwait(true);
        SelectedTeam = Teams.FirstOrDefault(t => t.TeamId == team.Id);
        DrawerTab = 1; // straight to Members: a new team is empty
        IsDrawerOpen = SelectedTeam is not null;
    }

    // ── Add member ─────────────────────────────────────────────────────────

    [RelayCommand]
    private void StartAddMember()
    {
        IsAddingMember = true;
        AddMemberTemplate = string.Empty;
        AddMemberName = string.Empty;
        AddMemberRole = nameof(AgentRole.General);
    }

    [RelayCommand]
    private void CancelAddMember() => IsAddingMember = false;

    [RelayCommand]
    private void SelectMemberTemplate(string templateName)
    {
        AddMemberTemplate = templateName;
        var t = _templates.FirstOrDefault(a => a.Name == templateName);
        if (t is null) return;
        AddMemberName = t.Name;
        AddMemberRole = t.Role.ToString();
    }

    [RelayCommand]
    private async Task ConfirmAddMemberAsync()
    {
        if (SelectedTeam is null || string.IsNullOrWhiteSpace(AddMemberName)) return;

        var template = _templates.FirstOrDefault(a => a.Name == AddMemberTemplate);
        if (!Enum.TryParse<AgentRole>(AddMemberRole, out var role)) role = AgentRole.General;

        var member = new TeamMemberInfo
        {
            Id = $"member-{Guid.NewGuid():N}",
            Name = AddMemberName.Trim(),
            Role = role,
            SystemPrompt = template?.SystemPrompt ?? $"You are a {AddMemberRole} agent.",
            AllowedTools = template?.AllowedTools,
            TeamId = SelectedTeam.TeamId,
            WorkspaceId = _activeContext.ActiveWorkspaceId ?? string.Empty,
            Template = string.IsNullOrEmpty(AddMemberTemplate) ? null : AddMemberTemplate,
            CreatedBy = App.SovrantUserId,
        };

        if (!await TryAsync(() => _workbench.AddMemberAsync(member)).ConfigureAwait(true)) return;
        IsAddingMember = false;
        StatusMessage = $"Added '{member.Name}' to team.";
        await LoadAllAsync().ConfigureAwait(true);
    }

    // ── Run ────────────────────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanRunTeam))]
    private async Task RunTeamAsync()
    {
        if (SelectedTeam is null || string.IsNullOrWhiteSpace(RunGoal) || IsRunning) return;

        IsRunning = true;
        RunStatus = "Starting…";
        RunOutput = string.Empty;

        try
        {
            var request = new EnsembleRunRequest
            {
                Goal = RunGoal,
                TeamId = SelectedTeam.TeamId,
                WorkspaceId = _activeContext.ActiveWorkspaceId ?? string.Empty,
                UserId = App.SovrantUserId,
                Permissions = "ask",
                ProjectId = string.IsNullOrEmpty(_activeContext.ActiveProjectId) ? null : _activeContext.ActiveProjectId,
                FolderId = _activeContext.ActiveFolderId,
            };

            var result = await _workbench.RunAsync(request).ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                RunStatus = result.Status;
                RunOutput = string.IsNullOrEmpty(result.Output) ? "(no output)" : result.Output;
            });
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                RunStatus = "Failed";
                RunOutput = ex.Message;
            });
        }
        finally
        {
            IsRunning = false;
        }
    }

    private bool CanRunTeam() => SelectedTeam is not null && !string.IsNullOrWhiteSpace(RunGoal) && !IsRunning;

    // ── Team profile / swarm / other ───────────────────────────────────────

    [RelayCommand]
    private async Task RemoveTeamAsync(TeamItemViewModel team)
    {
        if (!await TryAsync(() => _workbench.RemoveTeamAsync(team.TeamId)).ConfigureAwait(true)) return;
        StatusMessage = $"Removed team '{team.Name}'.";
        SelectedTeam = null;
        IsDrawerOpen = false;
        await LoadAllAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task RemoveMemberAsync(TeamMemberItemViewModel member)
    {
        if (SelectedTeam is null || !await TryAsync(() => _workbench.RemoveMemberAsync(SelectedTeam.TeamId, member.Id)).ConfigureAwait(true)) return;
        StatusMessage = $"Removed member '{member.Name}'.";
        await LoadAllAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task SaveTeamProfileAsync(TeamItemViewModel team)
    {
        if (!Enum.TryParse<TeamRunMode>(team.RunModeName, ignoreCase: true, out var runMode))
        {
            StatusMessage = $"Unknown run mode '{team.RunModeName}'.";
            return;
        }

        if (!Enum.TryParse<TeamDecompositionMode>(team.DecompositionModeName, ignoreCase: true, out var decompositionMode))
        {
            StatusMessage = $"Unknown decomposition mode '{team.DecompositionModeName}'.";
            return;
        }

        var profile = new TeamRunProfile(
            runMode, team.MaxConcurrent, team.FileLocksEnabled,
            team.QualityGateEnabled, team.QualityGateThreshold, decompositionMode);

        var saved = false;
        if (!await TryAsync(async () => saved = await _workbench.SaveProfileAsync(team.TeamId, profile).ConfigureAwait(true)).ConfigureAwait(true)) return;
        if (saved)
        {
            StatusMessage = $"Saved run profile for '{team.Name}'.";
            await LoadAllAsync().ConfigureAwait(true);
        }
        else
        {
            StatusMessage = $"Could not save '{team.Name}' — team not found.";
        }
    }

    partial void OnSelectedTeamChanged(TeamItemViewModel? value)
    {
        RaiseDrawerHeader();
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasNoSelection));
        RunTeamCommand.NotifyCanExecuteChanged();
    }

    partial void OnShowSwarmConfigChanged(bool value)
    {
        RaiseDrawerHeader();
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasNoSelection));
    }

    partial void OnIsCreatingChanged(bool value)
    {
        RaiseDrawerHeader();
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasNoSelection));
    }

    partial void OnRunGoalChanged(string value) => RunTeamCommand.NotifyCanExecuteChanged();

    private async Task LoadAllAsync()
    {
        IReadOnlyList<TeamWithMembers> found = [];
        if (!await TryAsync(async () => found = await _workbench.ListAsync().ConfigureAwait(true)).ConfigureAwait(true)) return;

        var previousTeamId = SelectedTeam?.TeamId;
        Teams.Clear();

        foreach (var (t, members) in found)
        {
            var item = new TeamItemViewModel
            {
                TeamId = t.Id,
                Name = t.Name,
                Description = t.Description ?? string.Empty,
                Subtitle = members.Count == 1 ? "1 agent" : $"{members.Count} agents",
                RunModeName = t.RunMode.ToString(),
                ModeLabel = t.RunMode.ToString(),
                MaxConcurrent = t.MaxConcurrent,
                FileLocksEnabled = t.FileLocksEnabled,
                QualityGateEnabled = t.QualityGateEnabled,
                QualityGateThreshold = t.QualityGateThreshold,
                DecompositionModeName = t.DecompositionMode.ToString(),
            };
            foreach (var m in members) item.Members.Add(ToViewModel(m));
            Teams.Add(item);
        }

        TeamCount = Teams.Count;
        if (previousTeamId is not null)
            SelectedTeam = Teams.FirstOrDefault(x => x.TeamId == previousTeamId);

        Subtitle = $"{TeamCount} teams - run solo, in sequence, in parallel, or as a swarm";
        Chips.Clear();
        Chips.Add(new GalleryChip("all", "All", Teams.Count));
        foreach (var mode in RunModeOptions)
            Chips.Add(new GalleryChip(mode, mode, Teams.Count(t => t.RunModeName == mode)));
        foreach (var c in Chips) c.IsSelected = c.Key == _category;
        ApplyFilter(resetPage: false);
    }

    private void LoadTemplateOptions()
    {
        TemplateOptions.Clear();
        TemplateOptions.Add(new AgentTemplateOptionViewModel { Name = string.Empty, Label = "— custom —" });
        foreach (var t in _templates)
            TemplateOptions.Add(new AgentTemplateOptionViewModel { Name = t.Name, Label = t.Name });
    }

    private static TeamMemberItemViewModel ToViewModel(TeamMemberInfo m) => new()
    {
        Id = m.Id,
        Name = m.Name,
        Role = m.Role.ToString(),
        Model = m.Model ?? string.Empty,
        ToolsSummary = BuildToolsSummary(m.AllowedTools),
    };

    private static string BuildToolsSummary(IReadOnlyList<string>? tools)
    {
        if (tools is null || tools.Count == 0) return "All tools";
        if (tools.Count <= 3) return string.Join(", ", tools);
        return $"{string.Join(", ", tools.Take(3))} +{tools.Count - 3} more";
    }

    [RelayCommand]
    private async Task ToggleSwarmAsync()
    {
        SwarmEnabled = !SwarmEnabled;
        await SaveSwarmConfigAsync().ConfigureAwait(true);
        await LoadAllAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task ToggleQualityGateAsync()
    {
        QualityGateEnabled = !QualityGateEnabled;
        await SaveSwarmConfigAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task SaveSwarmAsync()
    {
        await SaveSwarmConfigAsync().ConfigureAwait(true);
        StatusMessage = "Swarm defaults saved.";
        await LoadAllAsync().ConfigureAwait(true);
    }

    private async Task LoadSwarmConfigAsync()
    {
        var config = await _workbench.GetDefaultsAsync().ConfigureAwait(true);
        SwarmEnabled = config.Enabled;
        MaxConcurrent = config.MaxConcurrent;
        MaxTokenBudget = config.MaxTokenBudget;
        MaxRetries = config.MaxRetries;
        QualityGateEnabled = config.QualityGateEnabled;
        SwarmPermissions = config.Permissions;
        DecomposerLevel = config.DecomposerLevel;
        WorkerLevel = config.WorkerLevel;
        TaskTimeoutSeconds = config.TaskTimeoutSeconds;
    }

    private async Task SaveSwarmConfigAsync()
    {
        try
        {
            var config = new SwarmConfig
            {
                Enabled              = SwarmEnabled,
                MaxConcurrent        = MaxConcurrent,
                MaxTokenBudget       = MaxTokenBudget,
                MaxRetries           = MaxRetries,
                QualityGateEnabled   = QualityGateEnabled,
                Permissions          = SwarmPermissions,
                DecomposerLevel      = DecomposerLevel,
                WorkerLevel          = WorkerLevel,
                TaskTimeoutSeconds   = TaskTimeoutSeconds,
            };
            await _workbench.SaveDefaultsAsync(config).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
    }
}

public partial class TeamItemViewModel : ViewModelBase
{
    [ObservableProperty] private string _teamId = string.Empty;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private string _subtitle = string.Empty;
    [ObservableProperty] private string _runModeName = nameof(TeamRunMode.Parallel);
    [ObservableProperty] private string _modeLabel = string.Empty;
    [ObservableProperty] private int _maxConcurrent = 4;
    [ObservableProperty] private bool _fileLocksEnabled;
    [ObservableProperty] private bool _qualityGateEnabled;
    [ObservableProperty] private int _qualityGateThreshold = 7;
    [ObservableProperty] private string _decompositionModeName = nameof(TeamDecompositionMode.Off);

    public ObservableCollection<TeamMemberItemViewModel> Members { get; } = [];
}

public partial class TeamMemberItemViewModel : ViewModelBase
{
    [ObservableProperty] private string _id = string.Empty;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _role = string.Empty;
    [ObservableProperty] private string _model = string.Empty;
    [ObservableProperty] private string _toolsSummary = string.Empty;
}

public sealed class AgentTemplateOptionViewModel
{
    public string Name { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
}
