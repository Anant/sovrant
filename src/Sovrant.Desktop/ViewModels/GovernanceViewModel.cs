using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Conversation.Engines;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Desktop.ViewModels;

/// <summary>One row of the command rules table: a built-in rule with a switch, or an admin's rule that can be removed.</summary>
public sealed record CommandRuleRow(string Name, string Matches, string Source, string Message, bool IsDeny, bool IsOn, string? BuiltInId, CommandRule? Rule)
{
    public bool IsBuiltIn => BuiltInId is not null;
    public bool IsAdded => Rule is not null;
    public bool IsAsk => !IsDeny;
    public bool HasMessage => Message.Length > 0;
    public string Action => IsDeny ? "Deny" : "Ask each time";
    public double RowOpacity => IsOn ? 1 : 0.65;
}

/// <summary>One editable list of places on disk.</summary>
public partial class LocationListViewModel(string title, string emptyText, string example, string addLabel, Func<string, string?> getProblem, Action changed)
    : ViewModelBase
{
    public string Title => title;
    public bool HasTitle => title.Length > 0;
    public string EmptyText => emptyText;
    public string Example => example;
    public string AddLabel => addLabel;
    public ObservableCollection<string> Items { get; } = [];

    [ObservableProperty]
    private string _newLocation = string.Empty;

    [ObservableProperty]
    private string _problem = string.Empty;

    [RelayCommand]
    private void Add()
    {
        var location = NewLocation.Trim();
        if (location.Length == 0) return;
        Problem = getProblem(location) ?? string.Empty;
        if (Problem.Length > 0) return;
        if (!Items.Contains(location)) Items.Add(location);
        NewLocation = string.Empty;
        changed();
    }

    [RelayCommand]
    private void Remove(string location)
    {
        Items.Remove(location);
        changed();
    }

    internal void Show(IEnumerable<string> locations)
    {
        Items.Clear();
        foreach (var location in locations)
            Items.Add(location);
    }
}

public partial class GovernanceViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _governanceLevel = string.Empty;

    /// <summary>Phase 164: new chats run on Microsoft Agent Framework instead of Sovrant's own engine.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOwnEngine))]
    private bool _isMicrosoftEngine;

    public bool IsOwnEngine => !IsMicrosoftEngine;

    /// <summary>Saves the engine for new chats. Open chats keep the one they started with.</summary>
    [RelayCommand]
    private async Task ChooseEngineAsync(string engine)
    {
        if (_settings is null)
        {
            StatusMessage = "Settings store unavailable.";
            return;
        }

        try
        {
            await _settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.AgentEngine, engine);
            IsMicrosoftEngine = engine == AgentEngines.Microsoft;
            StatusMessage = "Saved.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
    }

    private async Task LoadEngineAsync() =>
        IsMicrosoftEngine = _settings is not null
            && await _settings.GetGlobalAsync(WorkspaceSettingsKeys.AgentEngine) == AgentEngines.Microsoft;

    [ObservableProperty]
    private bool _auditLogEnabled;

    /// <summary>Phase 145 stopgap: members may use file and shell tools on a shared Web server.</summary>
    [ObservableProperty]
    private bool _memberFileToolsEnabled;

    /// <summary>Phase 145 Part D: file and shell tools may run on a hosted server (Web, Server) at all.</summary>
    [ObservableProperty]
    private bool _hostFileToolsEnabled;

    /// <summary>The governance levels, in the order Web offers them.</summary>
    public IReadOnlyList<string> LevelOptions { get; } = ["Minimal", "Standard", "Strict"];

    /// <summary>The level shown in the selector. Picking another one saves it at once, like every other control here (it used to be display-only on Desktop; Web could change it).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AreRulesIgnored))]
    private string _selectedLevel = "Standard";

    private bool _loading;

    partial void OnSelectedLevelChanged(string value)
    {
        if (_loading || string.IsNullOrEmpty(value) || string.Equals(value, GovernanceLevel, StringComparison.OrdinalIgnoreCase)) return;
        GovernanceLevel = value;
        TestResult = null;
        SaveConfig();
    }

    public Sovrant.Runtime.Config.EnvLock LevelLock { get; } = Sovrant.Runtime.Config.EnvLock.ForSetting(Sovrant.Runtime.Workspaces.WorkspaceSettingsKeys.GovernanceLevel);

    // Phase 148: controls the server's environment sets while SOVRANT_ENV_OVERRIDE is on.
    public Sovrant.Runtime.Config.EnvLock AuditLogLock { get; } = Sovrant.Runtime.Config.EnvLock.ForSetting(Sovrant.Runtime.Workspaces.WorkspaceSettingsKeys.GovernanceAuditLog);
    public Sovrant.Runtime.Config.EnvLock HostToolsLock { get; } = Sovrant.Runtime.Config.EnvLock.ForSetting(Sovrant.Runtime.Workspaces.WorkspaceSettingsKeys.GovernanceHostFileTools);
    public Sovrant.Runtime.Config.EnvLock MemberToolsLock { get; } = Sovrant.Runtime.Config.EnvLock.ForSetting(Sovrant.Runtime.Workspaces.WorkspaceSettingsKeys.GovernanceMemberFileTools);
    public Sovrant.Runtime.Config.EnvLock BlockedLock { get; } = Sovrant.Runtime.Config.EnvLock.ForSetting(Sovrant.Runtime.Workspaces.WorkspaceSettingsKeys.GovernanceBlockedCommands);
    public Sovrant.Runtime.Config.EnvLock ProtectedLock { get; } = Sovrant.Runtime.Config.EnvLock.ForSetting(Sovrant.Runtime.Workspaces.WorkspaceSettingsKeys.GovernanceProtectedFiles);
    public Sovrant.Runtime.Config.EnvLock SecretsLock { get; } = Sovrant.Runtime.Config.EnvLock.ForSetting(Sovrant.Runtime.Workspaces.WorkspaceSettingsKeys.GovernanceSecretPatterns);

    [ObservableProperty]
    private string _newBlockedCommand = string.Empty;

    [ObservableProperty]
    private string _newProtectedFile = string.Empty;

    [ObservableProperty]
    private string _newSecretPattern = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public ObservableCollection<string> BlockedCommands { get; } = [];
    public ObservableCollection<string> ProtectedFiles { get; } = [];

    // Phase 161: command rules.
    private readonly List<CommandRule> _rules = [];
    private readonly HashSet<string> _disabledRules = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<CommandRuleRow> CommandRuleRows { get; } = [];
    public IReadOnlyList<string> RuleActionOptions { get; } = ["Deny", "Ask each time"];

    [ObservableProperty]
    private string _newRuleProgram = string.Empty;

    [ObservableProperty]
    private string _newRuleSubcommand = string.Empty;

    [ObservableProperty]
    private string _newRuleFlags = string.Empty;

    [ObservableProperty]
    private string _newRuleAction = "Deny";

    [ObservableProperty]
    private string _newRuleMessage = string.Empty;

    [ObservableProperty]
    private string _ruleProblem = string.Empty;

    [ObservableProperty]
    private string _testCommandText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestResult), nameof(IsTestBlocked), nameof(IsTestCaution), nameof(IsTestNoRule))]
    private CommandTestResult? _testResult;

    public bool HasTestResult => TestResult is not null;
    public bool IsTestBlocked => TestResult?.Outcome == CommandTestOutcome.Blocked;
    public bool IsTestCaution => TestResult?.Outcome is CommandTestOutcome.Asks or CommandTestOutcome.Warns;
    public bool IsTestNoRule => TestResult?.Outcome == CommandTestOutcome.NoRule;

    /// <summary>At Minimal the rules are listed but not applied, so the screen says so.</summary>
    public bool AreRulesIgnored => string.Equals(SelectedLevel, "Minimal", StringComparison.OrdinalIgnoreCase);
    public ObservableCollection<string> SecretPatterns { get; } = [];

    // Phase 161: commands that never ask, for everyone.
    public LocationListViewModel AlwaysAllowed { get; }

    [ObservableProperty]
    private string _activeApprovalsText = string.Empty;

    // Phase 161: the optional folder limit. On Desktop people choose their own folders, so it starts switched off.
    public LocationListViewModel AllowedLocations { get; }
    public LocationListViewModel BlockedLocations { get; }
    public LocationListViewModel AllowedSystemFolders { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolderLimitOff), nameof(HasNoLocations))]
    private bool _isFolderLimitOn;

    public bool IsFolderLimitOff => !IsFolderLimitOn;

    /// <summary>Switched on but still empty, so nothing is limited yet.</summary>
    public bool HasNoLocations => IsFolderLimitOn && AllowedLocations.Items.Count + BlockedLocations.Items.Count == 0;

    [ObservableProperty]
    private string _pathToTry = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPathResult), nameof(IsPathAllowed), nameof(IsPathRefused))]
    private FolderCheck? _pathResult;

    public bool HasPathResult => PathResult is not null;
    public bool IsPathAllowed => PathResult?.Outcome == FolderOutcome.Allowed;
    public bool IsPathRefused => HasPathResult && !IsPathAllowed;

    private readonly IWorkspaceSettingsStore? _settings;
    private readonly LiveSettingsRegistry? _liveSettings;
    private readonly IRememberedApprovalService? _approvals;

    public GovernanceViewModel(IWorkspaceSettingsStore? settings = null, LiveSettingsRegistry? liveSettings = null, IRememberedApprovalService? approvals = null,
        Sovrant.Voice.VoiceInput? voice = null)
    {
        _approvals = approvals;
        LoadVoice(voice);
        AlwaysAllowed = new(string.Empty, "Nothing is always allowed.", "Commands start with, for example npm test", "Add", RememberableCommand.GetPrefixProblem, SaveConfig);
        _settings = settings;
        _liveSettings = liveSettings;
        AllowedLocations = new("Allowed locations", "Empty means anywhere.", @"C:\Projects\** or /home/me/work/**", "Add", FolderRules.GetLocationProblem, FoldersChanged);
        BlockedLocations = new("Blocked locations", "Nothing blocked.", @"C:\Users\*\AppData\**", "Add", FolderRules.GetLocationProblem, FoldersChanged);
        AllowedSystemFolders = new(string.Empty, "No exceptions.", @"C:\ProgramData\OurApp", "Allow this system folder", FolderRules.GetSystemFolderProblem, FoldersChanged);
        LoadConfig();
        _ = LoadEngineAsync();
        _ = LoadViewsAsync();
        _ = CountApprovalsAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        LoadConfig();
        await LoadEngineAsync();
        await LoadViewsAsync();
        await CountApprovalsAsync();
    }

    private async Task CountApprovalsAsync()
    {
        var active = _approvals is null ? 0 : await _approvals.CountCommandsAsync();
        ActiveApprovalsText = $"People can also allow a command for one chat or one hour from the approval card. Those choices are listed in their Settings and can be revoked there. Right now: {active} active.";
    }

    [RelayCommand]
    private void AddBlockedCommand()
    {
        var cmd = NewBlockedCommand.Trim();
        if (string.IsNullOrEmpty(cmd) || BlockedCommands.Contains(cmd)) return;
        BlockedCommands.Add(cmd);
        NewBlockedCommand = string.Empty;
        SaveConfig();
    }

    [RelayCommand]
    private void RemoveBlockedCommand(string command)
    {
        BlockedCommands.Remove(command);
        SaveConfig();
    }

    [RelayCommand]
    private void AddCommandRule()
    {
        var action = NewRuleAction == "Deny" ? CommandRuleAction.Deny : CommandRuleAction.Ask;
        var rule = CommandRule.Create(NewRuleProgram, NewRuleSubcommand, NewRuleFlags, action, NewRuleMessage);
        RuleProblem = rule.GetProblem()
            ?? (_rules.Exists(rule.HasSameMatchAs) ? "There is already a rule for this command. Remove it first." : string.Empty);
        if (RuleProblem.Length > 0) return;
        _rules.Add(rule);
        NewRuleProgram = NewRuleSubcommand = NewRuleFlags = NewRuleMessage = string.Empty;
        RulesChanged();
    }

    [RelayCommand]
    private void RemoveCommandRule(CommandRuleRow row)
    {
        if (row.Rule is null) return;
        _rules.Remove(row.Rule);
        RulesChanged();
    }

    [RelayCommand]
    private void ToggleBuiltInRule(CommandRuleRow row)
    {
        if (row.BuiltInId is null) return;
        if (!_disabledRules.Remove(row.BuiltInId)) _disabledRules.Add(row.BuiltInId);
        RulesChanged();
    }

    [RelayCommand]
    private void TestCommand() =>
        TestResult = string.IsNullOrWhiteSpace(TestCommandText) ? null : CommandRules.Test(BuildConfig(), TestCommandText.Trim());

    private void RulesChanged()
    {
        ShowRules();
        TestResult = null;
        SaveConfig();
    }

    private void ShowRules()
    {
        CommandRuleRows.Clear();
        foreach (var rule in CommandRules.BuiltIn)
            CommandRuleRows.Add(new(rule.Name, rule.Matches, "Built in", string.Empty, true, !_disabledRules.Contains(rule.Id), rule.Id, null));
        foreach (var rule in _rules)
            CommandRuleRows.Add(new(rule.Matches, rule.Matches, "Added by an admin", rule.Message, rule.Action == CommandRuleAction.Deny, true, null, rule));
    }

    [RelayCommand]
    private void SetFolderLimit()
    {
        IsFolderLimitOn = true;
        FoldersChanged();
    }

    [RelayCommand]
    private void TurnOffFolderLimit()
    {
        IsFolderLimitOn = false;
        FoldersChanged();
    }

    [RelayCommand]
    private void TryPath() =>
        PathResult = string.IsNullOrWhiteSpace(PathToTry) ? null : FolderRules.Check(BuildConfig(), PathToTry.Trim());

    private void FoldersChanged()
    {
        PathResult = null;
        OnPropertyChanged(nameof(HasNoLocations));
        SaveConfig();
    }

    [RelayCommand]
    private void AddProtectedFile()
    {
        var file = NewProtectedFile.Trim();
        if (string.IsNullOrEmpty(file) || ProtectedFiles.Contains(file)) return;
        ProtectedFiles.Add(file);
        NewProtectedFile = string.Empty;
        SaveConfig();
    }

    [RelayCommand]
    private void RemoveProtectedFile(string file)
    {
        ProtectedFiles.Remove(file);
        SaveConfig();
    }

    [RelayCommand]
    private void AddSecretPattern()
    {
        var pattern = NewSecretPattern.Trim();
        if (string.IsNullOrEmpty(pattern) || SecretPatterns.Contains(pattern)) return;
        SecretPatterns.Add(pattern);
        NewSecretPattern = string.Empty;
        SaveConfig();
    }

    [RelayCommand]
    private void RemoveSecretPattern(string pattern)
    {
        SecretPatterns.Remove(pattern);
        SaveConfig();
    }

    [RelayCommand]
    private void ToggleAuditLog()
    {
        AuditLogEnabled = !AuditLogEnabled;
        SaveConfig();
    }

    [RelayCommand]
    private void ToggleHostFileTools()
    {
        HostFileToolsEnabled = !HostFileToolsEnabled;
        SaveConfig();
    }

    [RelayCommand]
    private void ToggleMemberFileTools()
    {
        MemberFileToolsEnabled = !MemberFileToolsEnabled;
        SaveConfig();
    }

    private void LoadConfig()
    {
        var config = GovernanceConfig.Load(_settings);

        _loading = true;
        GovernanceLevel = config.Level.ToString();
        SelectedLevel = LevelOptions.FirstOrDefault(l => string.Equals(l, GovernanceLevel, StringComparison.OrdinalIgnoreCase)) ?? "Standard";
        _loading = false;
        AuditLogEnabled = config.AuditLog;
        MemberFileToolsEnabled = config.MemberFileTools;
        HostFileToolsEnabled = config.HostFileTools;

        BlockedCommands.Clear();
        foreach (var cmd in config.BlockedCommands)
            BlockedCommands.Add(cmd);

        _rules.Clear();
        _rules.AddRange(config.CommandRules);
        _disabledRules.Clear();
        _disabledRules.UnionWith(config.DisabledCommandRules);
        ShowRules();

        AlwaysAllowed.Show(config.AlwaysAllowedCommands);
        AllowedLocations.Show(config.AllowedLocations);
        BlockedLocations.Show(config.BlockedLocations);
        AllowedSystemFolders.Show(config.AllowedSystemFolders);
        IsFolderLimitOn = config.HasFolderLimit;

        ProtectedFiles.Clear();
        foreach (var f in config.ProtectedFiles)
            ProtectedFiles.Add(f);

        SecretPatterns.Clear();
        foreach (var p in config.SecretPatterns)
            SecretPatterns.Add(p);
    }

    private GovernanceConfig BuildConfig()
    {
        var config = new GovernanceConfig
        {
            GovernanceLevelName = Enum.TryParse<Sovrant.Runtime.Governance.GovernanceLevel>(GovernanceLevel, ignoreCase: true, out var lvl)
                ? lvl.ToString() // the loader parses it ignoring case
                : "standard",
            AuditLog = AuditLogEnabled,
            MemberFileTools = MemberFileToolsEnabled,
            HostFileTools = HostFileToolsEnabled,
        };

        foreach (var cmd in BlockedCommands)
            config.BlockedCommands.Add(cmd);
        foreach (var rule in _rules)
            config.CommandRules.Add(rule);
        foreach (var id in _disabledRules)
            config.DisabledCommandRules.Add(id);
        foreach (var command in AlwaysAllowed.Items)
            config.AlwaysAllowedCommands.Add(command);
        config.FolderLimitOff = !IsFolderLimitOn;
        foreach (var l in AllowedLocations.Items)
            config.AllowedLocations.Add(l);
        foreach (var l in BlockedLocations.Items)
            config.BlockedLocations.Add(l);
        foreach (var l in AllowedSystemFolders.Items)
            config.AllowedSystemFolders.Add(l);
        foreach (var f in ProtectedFiles)
            config.ProtectedFiles.Add(f);
        foreach (var p in SecretPatterns)
            config.SecretPatterns.Add(p);
        return config;
    }

    private async void SaveConfig()
    {
        if (_settings is null)
        {
            StatusMessage = "Settings store unavailable.";
            return;
        }

        try
        {
            await BuildConfig().SaveToStoreAsync(_settings).ConfigureAwait(false);
            _liveSettings?.ReloadAll();
            StatusMessage = "Saved.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
    }
}
