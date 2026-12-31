using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Api.Config;
using Sovrant.Desktop.Adapters;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Desktop.ViewModels;

/// <summary>One choice in a drop-down: what is stored, and the words for it.</summary>
public sealed record SettingChoice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

// Phase 158 - the General tab: everything a person can set for themselves. Every control saves its own value as soon as
// it changes; only the password has a dialog. The Web page has the same sections.
public partial class SettingsViewModel
{
    // One save at a time, in the order the changes were made, so the last change is the one that stays.
    private readonly SemaphoreSlim _saving = new(1, 1);
    private bool _generalLoaded;
    private ChatDefaults _defaults = new(null, null, true);

    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private SettingChoice<string>? _theme;
    [ObservableProperty] private bool _reduceMotion;
    [ObservableProperty] private string _maxTokensText = string.Empty;
    [ObservableProperty] private bool _intentCheck = true;
    [ObservableProperty] private bool _replyCharts = true;
    [ObservableProperty] private bool _followInstructions = true;
    [ObservableProperty] private bool _checkCode = true;
    [ObservableProperty] private SettingChoice<WebSearchBackend>? _webSearch;
    [ObservableProperty] private SettingChoice<PermissionMode>? _permission;

    /// <summary>Why the last change on this tab was not kept, or empty.</summary>
    [ObservableProperty] private string _generalProblem = string.Empty;

    public static bool IsConnected => App.IsConnectedToServer;

    // Connected to a server, a person's name and chat defaults are kept there.
    private IUserPreferenceStore Personal =>
        App.IsConnectedToServer && App.Services?.GetService(typeof(IServerPreferences)) is IServerPreferences server ? server : _prefs;
    public static bool IsOnThisComputer => !App.IsConnectedToServer;

    public string Email => (_principal as Auth.DesktopPrincipalAccessor)?.Email ?? App.SovrantUserId;
    public string EmailName => PersonName.FromLabel(Email);
    public string Role => _principal?.IsAdmin == true ? "Admin" : "Member";
    /// <summary>"Workspace: Role", one line each, the first few until "Show all"; empty when connected to a server.</summary>
    public string WorkspaceRoles => string.Join(Environment.NewLine,
        ShowAllWorkspaces ? _workspaceLines : _workspaceLines.Take(WorkspaceRoleLine.ShownAtFirst));
    public bool HasMoreWorkspaces => _workspaceLines.Count > WorkspaceRoleLine.ShownAtFirst;
    public string WorkspaceToggleText => ShowAllWorkspaces ? "Show fewer" : string.Create(CultureInfo.InvariantCulture, $"Show all {_workspaceLines.Count}");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WorkspaceRoles), nameof(WorkspaceToggleText))]
    private bool _showAllWorkspaces;

    private IReadOnlyList<WorkspaceRoleLine> _workspaceLines = [];

    internal void SetWorkspaces(IReadOnlyList<WorkspaceRoleLine> lines)
    {
        _workspaceLines = lines;
        foreach (var name in new[] { nameof(WorkspaceRoles), nameof(HasMoreWorkspaces), nameof(WorkspaceToggleText) })
            OnPropertyChanged(name);
    }

    [RelayCommand]
    private void ToggleWorkspaces() => ShowAllWorkspaces = !ShowAllWorkspaces;

    public static int NameMaxLength => PersonName.MaxLength;

    public IReadOnlyList<SettingChoice<string>> Themes { get; } =
        [new(ThemePreference.FollowSystem, "System"), new(ThemePreference.Light, "Light"), new(ThemePreference.Dark, "Dark")];

    public IReadOnlyList<SettingChoice<WebSearchBackend>> WebSearches { get; } =
        ChatDefaults.WebSearchChoices.Select(b => new SettingChoice<WebSearchBackend>(b, ChatDefaults.Describe(b))).ToList();

    /// <summary>On their own computer people are in charge; connected to a server, only its admins can turn the questions off.</summary>
    public IReadOnlyList<SettingChoice<PermissionMode>> Permissions => _permissions ??=
        PermissionModeText.Choices(IsOnThisComputer || _principal?.IsAdmin == true)
            .Select(m => new SettingChoice<PermissionMode>(m, PermissionModeText.Describe(m))).ToList();
    private IReadOnlyList<SettingChoice<PermissionMode>>? _permissions;

    public bool CanSetMaxTokens => !_defaults.MaxTokensSetByAdmin;
    public bool CanSetWebSearch => !_defaults.WebSearchSetByAdmin;
    public string MaxTokensHelp => CanSetMaxTokens ? "Ceiling for a single response." : "Set by your admin.";
    public string WebSearchHelp => CanSetWebSearch ? "Which search a chat may use." : "Set by your admin.";

    public static string Version => InstallInfo.Version;
    public string DataFolder => IsConnected || _bootstrap is null
        ? "On the connected server"
        : string.Join(Environment.NewLine, InstallInfo.DataFolders(_bootstrap));

    internal async Task LoadGeneralAsync()
    {
        _generalLoaded = false;
        Theme = Themes.First(t => t.Value == ThemePreference.Current);
        ReduceMotion = ThemePreference.ReduceMotion;
        Permission = Permissions.FirstOrDefault(p => p.Value == _permissionModeAccessor.Mode) ?? Permissions[0];
        try
        {
            // A server's workspace settings aren't readable from here, so only the roles are listed then.
            var workspaceSettings = IsOnThisComputer ? _wsSettings : null;
            if (App.Services?.GetService(typeof(IWorkspaceService)) is IWorkspaceService workspaces)
                SetWorkspaces(await WorkspaceRoleLine.ListAsync(workspaces, App.SovrantUserId, workspaceSettings));
            DisplayName = await PersonName.GetChosenAsync(Personal, App.SovrantUserId) ?? string.Empty;
            _defaults = await ChatDefaults.LoadAsync(App.SovrantUserId, Personal, workspaceSettings, _webSearchOptions);
            MaxTokensText = (_defaults.MaxTokens ?? _config.MaxTokens).ToString(CultureInfo.InvariantCulture);
            IntentCheck = _defaults.IntentCheck;
            ReplyCharts = _defaults.Charts;
            FollowInstructions = _defaults.FollowInstructions;
            CheckCode = _defaults.CheckCode;
            var search = _defaults.WebSearch ?? _config.WebSearchOverride ?? _webSearchOptions?.Backend ?? WebSearchBackend.Auto;
            WebSearch = WebSearches.FirstOrDefault(w => w.Value == search) ?? WebSearches[0];
            foreach (var name in new[] { nameof(CanSetMaxTokens), nameof(CanSetWebSearch), nameof(MaxTokensHelp), nameof(WebSearchHelp) })
                OnPropertyChanged(name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            GeneralProblem = $"Couldn't read your settings: {ex.Message}";
        }
        finally { _generalLoaded = true; }
    }

    // ── Every change saves its own value ───────────────────────────────────

    partial void OnDisplayNameChanged(string value) => _ = SaveGeneralAsync(async () =>
    {
        var kept = await PersonName.SetAsync(Personal, App.SovrantUserId, value);
        ShowWithoutSaving(() => DisplayName = kept);
        await App.ShowCurrentUserAsync();
    });

    partial void OnThemeChanged(SettingChoice<string>? value)
    {
        if (value is null || !_generalLoaded) return;
        ThemePreference.Apply(value.Value);
        _ = SaveGeneralAsync(() => Personal.SetAsync(App.SovrantUserId, UserPreferenceKeys.Theme, value.Value));
    }

    partial void OnReduceMotionChanged(bool value)
    {
        if (!_generalLoaded) return;
        ThemePreference.ApplyReduceMotion(value);
        _ = SaveGeneralAsync(() => Personal.SetAsync(App.SovrantUserId, UserPreferenceKeys.ReduceMotion, value ? "true" : "false"));
    }

    partial void OnMaxTokensTextChanged(string value) => _ = SaveGeneralAsync(async () =>
    {
        if (!int.TryParse(value.Trim(), NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out var tokens))
        {
            ShowWithoutSaving(() => MaxTokensText = _config.MaxTokens.ToString(CultureInfo.InvariantCulture));
            throw new FormatException("Max tokens must be a whole number.");
        }
        _config.MaxTokens = await ChatDefaults.SaveMaxTokensAsync(Personal, App.SovrantUserId, tokens);
        ShowWithoutSaving(() => MaxTokensText = _config.MaxTokens.ToString(CultureInfo.InvariantCulture));
    });

    partial void OnIntentCheckChanged(bool value) => _ = SaveGeneralAsync(
        () => Personal.SetAsync(App.SovrantUserId, UserPreferenceKeys.IntentCheck, value ? "true" : "false"));

    partial void OnReplyChartsChanged(bool value) => _ = SaveGeneralAsync(
        () => Personal.SetAsync(App.SovrantUserId, UserPreferenceKeys.ReplyCharts, value ? "true" : "false"));

    partial void OnFollowInstructionsChanged(bool value) => _ = SaveGeneralAsync(
        () => Personal.SetAsync(App.SovrantUserId, UserPreferenceKeys.FollowFolderInstructions, value ? "true" : "false"));

    partial void OnCheckCodeChanged(bool value) => _ = SaveGeneralAsync(
        () => Personal.SetAsync(App.SovrantUserId, UserPreferenceKeys.CheckCodeChanges, value ? "true" : "false"));

    partial void OnWebSearchChanged(SettingChoice<WebSearchBackend>? value) => _ = SaveGeneralAsync(async () =>
    {
        if (value is null) return;
        await Personal.SetAsync(App.SovrantUserId, UserPreferenceKeys.WebSearch, value.Value.ToString());
        _config.WebSearchOverride = value.Value;
    });

    partial void OnPermissionChanged(SettingChoice<PermissionMode>? value)
    {
        if (value is null || !_generalLoaded) return;
        _permissionModeAccessor.Mode = value.Value;
        _config.PermissionMode = value.Value;
        _ = SaveGeneralAsync(() => Personal.SetAsync(App.SovrantUserId, UserPreferenceKeys.PermissionMode, value.Value.ToString()));
    }

    private void ShowWithoutSaving(Action show)
    {
        _generalLoaded = false;
        try { show(); }
        finally { _generalLoaded = true; }
    }

    private async Task SaveGeneralAsync(Func<Task> save)
    {
        if (!_generalLoaded) return;
        await _saving.WaitAsync();
        try
        {
            GeneralProblem = string.Empty;
            await save();
            StatusMessage = "Saved.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusMessage = string.Empty;
            GeneralProblem = $"Couldn't save: {ex.Message}";
        }
        finally { _saving.Release(); }
    }

    // ── Password: its own dialog, because a half-typed password must never be stored ──

    [ObservableProperty] private bool _isPasswordOpen;
    [ObservableProperty] private string _passwordProblem = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChangePasswordCommand))]
    private string _currentPassword = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChangePasswordCommand))]
    private string _newPassword = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChangePasswordCommand))]
    private string _newPasswordAgain = string.Empty;

    [RelayCommand]
    private void OpenPassword()
    {
        ClearPassword();
        IsPasswordOpen = true;
    }

    [RelayCommand]
    private void ClosePassword()
    {
        if (ChangePasswordCommand.IsRunning) return;
        IsPasswordOpen = false;
        ClearPassword();
    }

    private void ClearPassword()
    {
        CurrentPassword = NewPassword = NewPasswordAgain = string.Empty;
        PasswordProblem = string.Empty;
    }

    private bool CanChangePassword => CurrentPassword.Length > 0 && NewPassword.Length > 0 && NewPasswordAgain.Length > 0;

    [RelayCommand(CanExecute = nameof(CanChangePassword))]
    private async Task ChangePasswordAsync()
    {
        if (_identity is null) return;
        if (NewPassword != NewPasswordAgain)
        {
            PasswordProblem = "The two new passwords don't match.";
            return;
        }
        PasswordProblem = string.Empty;
        try
        {
            await _identity.ChangePasswordAsync(App.SovrantUserId, CurrentPassword, NewPassword);
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException)
        {
            PasswordProblem = ex.Message;
            return;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            PasswordProblem = "The server didn't answer. Your password was not changed.";
            return;
        }
        IsPasswordOpen = false;
        ClearPassword();
        // Every sign-in has ended by now, this one included.
        await SignInAgain("Your password is changed. Sign in with the new one.");
    }

    /// <summary>What happens after the password changes; tests replace it, because it opens the sign-in window.</summary>
    internal Func<string, Task> SignInAgain { get; set; } = notice => App.LogoutAsync(notice);
}
