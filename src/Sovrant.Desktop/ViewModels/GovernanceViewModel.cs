using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation.Engines;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Mcp.Views;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Users;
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
    private Task ChooseEngineAsync(string engine)
    {
        IsMicrosoftEngine = engine == AgentEngines.Microsoft;
        return SaveConfigAsync();
    }

    /// <summary>Whether apps built with AG-UI may use the server (Phase 163).</summary>
    [ObservableProperty]
    private bool _isAgUiOn;

    [RelayCommand]
    private Task ToggleAgUiAsync()
    {
        IsAgUiOn = !IsAgUiOn;
        return SaveConfigAsync();
    }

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

    // Phase 148: controls the environment sets while SOVRANT_ENV_OVERRIDE is on. Connected, the server's.
    [ObservableProperty]
    private EnvLock _levelLock = new((string?)null);

    [ObservableProperty]
    private EnvLock _auditLogLock = new((string?)null);

    [ObservableProperty]
    private EnvLock _hostToolsLock = new((string?)null);

    [ObservableProperty]
    private EnvLock _memberToolsLock = new((string?)null);

    [ObservableProperty]
    private EnvLock _blockedLock = new((string?)null);

    [ObservableProperty]
    private EnvLock _protectedLock = new((string?)null);

    [ObservableProperty]
    private EnvLock _secretsLock = new((string?)null);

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

    private readonly IGovernanceAdmin? _admin;

    /// <summary>The settings as last read or saved. A save sends only what differs from them.</summary>
    private GovernanceSettings? _saved;

    /// <summary>The server's code folders, while connected to one. Null otherwise.</summary>
    public CodeFoldersViewModel? ServerFolders { get; }

    public bool IsConnected => ServerFolders is not null;
    public bool IsLocal => ServerFolders is null;

    public GovernanceViewModel(IWorkspaceSettingsStore? settings = null, LiveSettingsRegistry? liveSettings = null, IRememberedApprovalService? approvals = null,
        Sovrant.Voice.VoiceInput? voice = null, IGovernanceAdmin? admin = null, ICodeFolderAdmin? codeFolders = null,
        IUserService? users = null)
    {
        _admin = admin ?? (settings is null ? null : new GovernanceAdmin(settings, liveSettings ?? new LiveSettingsRegistry(), approvals));
        if (App.IsConnectedToServer && codeFolders is not null)
        {
            ServerFolders = new CodeFoldersViewModel(codeFolders, users);
            ServerFolders.Changed += (_, _) => PathResult = null;
        }

        LoadVoice(voice);
        AlwaysAllowed = new(string.Empty, "Nothing is always allowed.", "Commands start with, for example npm test", "Add", RememberableCommand.GetPrefixProblem, SaveConfig);
        AllowedLocations = new("Allowed locations", "Empty means anywhere.", @"C:\Projects\** or /home/me/work/**", "Add", FolderRules.GetLocationProblem, FoldersChanged);
        BlockedLocations = new("Blocked locations", "Nothing blocked.", @"C:\Users\*\AppData\**", "Add", FolderRules.GetLocationProblem, FoldersChanged);
        AllowedSystemFolders = new(string.Empty, "No exceptions.", @"C:\ProgramData\OurApp", "Allow this system folder", FolderRules.GetSystemFolderProblem, FoldersChanged);
        _ = LoadConfigAsync();
        _ = ServerFolders?.LoadAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await LoadConfigAsync();
        if (ServerFolders is not null)
            await ServerFolders.LoadAsync();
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
    private async Task TestCommandAsync() =>
        TestResult = _admin is null || string.IsNullOrWhiteSpace(TestCommandText) ? null : await _admin.TestCommandAsync(TestCommandText.Trim());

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
    private async Task TryPathAsync() =>
        PathResult = _admin is null || string.IsNullOrWhiteSpace(PathToTry) ? null : await _admin.TestPathAsync(PathToTry.Trim());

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

    private async Task LoadConfigAsync()
    {
        if (_admin is null) return;
        try
        {
            Show(await _admin.GetAsync());
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
        {
            StatusMessage = $"Couldn't read the settings: {ex.Message}";
        }
    }

    private void Show(GovernanceSettings settings)
    {
        _loading = true;
        IsMicrosoftEngine = settings.Engine == AgentEngines.Microsoft;
        ViewMode = IntegrationViews.ModeFrom(settings.IntegrationViews);
        GovernanceLevel = LevelOptions.FirstOrDefault(l => string.Equals(l, settings.Level, StringComparison.OrdinalIgnoreCase)) ?? "Standard";
        SelectedLevel = GovernanceLevel;
        _loading = false;
        IsAgUiOn = settings.AgUi;
        AuditLogEnabled = settings.AuditLog;
        MemberFileToolsEnabled = settings.MemberFileTools;
        HostFileToolsEnabled = settings.HostFileTools;

        BlockedCommands.Clear();
        foreach (var cmd in settings.BlockedCommands)
            BlockedCommands.Add(cmd);

        _rules.Clear();
        _rules.AddRange(settings.CommandRules);
        _disabledRules.Clear();
        _disabledRules.UnionWith(settings.DisabledCommandRules);
        ShowRules();

        AlwaysAllowed.Show(settings.AlwaysAllowedCommands);
        AllowedLocations.Show(settings.AllowedLocations);
        BlockedLocations.Show(settings.BlockedLocations);
        AllowedSystemFolders.Show(settings.AllowedSystemFolders);
        IsFolderLimitOn = !settings.FolderLimitOff && settings.AllowedLocations.Count + settings.BlockedLocations.Count > 0;

        ProtectedFiles.Clear();
        foreach (var f in settings.ProtectedFiles)
            ProtectedFiles.Add(f);

        SecretPatterns.Clear();
        foreach (var p in settings.SecretPatterns)
            SecretPatterns.Add(p);

        EnvLock Lock(string name) => new(settings.Locked.GetValueOrDefault(name));
        LevelLock = Lock("level");
        AuditLogLock = Lock("audit_log");
        HostToolsLock = Lock("host_file_tools");
        MemberToolsLock = Lock("member_file_tools");
        BlockedLock = Lock("blocked_commands");
        ProtectedLock = Lock("protected_files");
        SecretsLock = Lock("secret_patterns");
        ActiveApprovalsText = $"People can also allow a command for one chat or one hour from the approval card. Those choices are listed in their Settings and can be revoked there. Right now: {settings.ActiveApprovals} active.";

        _saved = Current(settings);
    }

    /// <summary>What the screen says now, on top of <paramref name="basis"/>.</summary>
    private GovernanceSettings Current(GovernanceSettings basis) => basis with
    {
        Engine = IsMicrosoftEngine ? AgentEngines.Microsoft : AgentEngines.Sovrant,
        IntegrationViews = ViewMode switch { IntegrationViewMode.Off => "off", IntegrationViewMode.Always => "always", _ => "ask" },
        Level = GovernanceLevel,
        AgUi = IsAgUiOn,
        AuditLog = AuditLogEnabled,
        MemberFileTools = MemberFileToolsEnabled,
        HostFileTools = HostFileToolsEnabled,
        BlockedCommands = [.. BlockedCommands],
        CommandRules = [.. _rules],
        DisabledCommandRules = [.. _disabledRules],
        AlwaysAllowedCommands = [.. AlwaysAllowed.Items],
        // Connected, the server's code folders are saved by their own card.
        AllowedLocations = IsConnected ? basis.AllowedLocations : [.. AllowedLocations.Items],
        FolderLimitOff = IsConnected ? basis.FolderLimitOff : !IsFolderLimitOn,
        BlockedLocations = [.. BlockedLocations.Items],
        AllowedSystemFolders = [.. AllowedSystemFolders.Items],
        ProtectedFiles = [.. ProtectedFiles],
        SecretPatterns = [.. SecretPatterns],
    };

    private async void SaveConfig() => await SaveConfigAsync();

    private async Task SaveConfigAsync()
    {
        if (_admin is null || _saved is null)
        {
            StatusMessage = "Settings store unavailable.";
            return;
        }

        var current = Current(_saved);
        if (GovernanceChanges.Between(_saved, current) is not { } changes) return;
        try
        {
            if (await _admin.SaveAsync(changes) is { } problem)
            {
                StatusMessage = $"Save failed: {problem}";
                return;
            }

            _saved = current;
            StatusMessage = "Saved.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
    }
}
