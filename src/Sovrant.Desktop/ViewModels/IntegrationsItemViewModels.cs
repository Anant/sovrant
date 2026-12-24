using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Desktop.ViewModels;

public partial class CatalogEntryViewModel : ViewModelBase
{
    private readonly CatalogEntry _entry;

    [ObservableProperty]
    private bool _isAlreadyConnected;

    public CatalogEntryViewModel(CatalogEntry entry) => _entry = entry;

    public string Id => _entry.Id;
    public string Name => _entry.Name;
    public string Category => _entry.Category;
    public string Icon => _entry.Icon;
    public string Description => _entry.Description;
    public IntegrationKind Kind => _entry.Kind;
    public IntegrationTier Tier => _entry.Tier;
    public bool NeedsApiKey => _entry.NeedsApiKey;
    public bool NeedsEndpoint => _entry.NeedsEndpoint;
    public bool RequiresOAuth => _entry.RequiresOAuth;
    public string? ApiKeyLabel => _entry.ApiKeyLabel;
    public string? ApiKeyEnvVar => _entry.ApiKeyEnvVar;
    public string? ApiKeyHeader => _entry.ApiKeyHeader;
    public string? EndpointLabel => _entry.EndpointLabel;
    public string? DefaultCommand => _entry.DefaultCommand;
    public IReadOnlyList<string>? DefaultArgs => _entry.DefaultArgs;
    public string? EndpointTemplate => _entry.EndpointTemplate;
    public string? SettingsSection => _entry.SettingsSection;
    public string? GroupName => _entry.GroupName;
    public string? TabLabel => _entry.TabLabel;
    public bool IsLlmProvider => _entry.Kind == IntegrationKind.LlmProvider;
    public Uri? OAuthAuthorizationUrl => _entry.OAuthAuthorizationUrl;
    public Uri? OAuthTokenUrl => _entry.OAuthTokenUrl;
    public IReadOnlyList<string>? OAuthScopes => _entry.OAuthScopes;
    public bool HasOAuthMetadata => _entry.HasOAuthMetadata;
}

public partial class McpServerItem : ViewModelBase
{
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _command = string.Empty;
    [ObservableProperty] private string _argsSummary = string.Empty;
    [ObservableProperty] private string _url = string.Empty;
    [ObservableProperty] private string _transport = "stdio";
    [ObservableProperty] private bool _hasOAuth;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private int _toolCount;
    [ObservableProperty] private bool _envEditing;
    [ObservableProperty] private string _envStatus = string.Empty;

    // Phase 139 — why it isn't connected and what happens next.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsUnavailable), nameof(IsCredentialFailure), nameof(IsNetworkFailure),
        nameof(FailureReason), nameof(FailureNextStep), nameof(RetryNote), nameof(RowStatus))]
    private McpServerStatus? _status;

    [ObservableProperty] private bool _isRetrying;

    public bool IsUnavailable => Status?.Failure is not null;
    public bool IsCredentialFailure => Status?.Failure?.Kind == McpFailureKind.Credentials;
    public bool IsNetworkFailure => IsUnavailable && !IsCredentialFailure;
    public string FailureReason => Status?.Failure?.Reason ?? string.Empty;
    public string FailureNextStep => Status?.NextStep ?? string.Empty;
    public string RetryNote => Status?.RetryNote(DateTimeOffset.UtcNow) ?? string.Empty;
    public string RowStatus => Status?.Failure is { } f ? $"Unavailable · {f.ShortLabel}" : string.Empty;

    public void RefreshRetryNote() => OnPropertyChanged(nameof(RetryNote));

    public ObservableCollection<string> ToolNames { get; } = [];
    public ObservableCollection<TrustRuleViewModel> TrustRules { get; } = [];
    public ObservableCollection<EnvVarRowViewModel> EnvEditRows { get; } = [];
    public Dictionary<string, string> EnvVars { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.Ordinal);
    public string Markdown { get; set; } = string.Empty;
}

public partial class TrustRuleViewModel : ViewModelBase
{
    public string RuleId { get; init; } = string.Empty;
    public string ToolPattern { get; init; } = string.Empty;
    public string Action { get; init; } = string.Empty;
    public string? Reason { get; init; }
    public IRelayCommand? RemoveCommand { get; init; }

    public string ActionBadgeColor => Action switch
    {
        "Block" => "#cc3333",
        "Allow" => "#16a34a",
        _ => "#d97706",
    };
}

public partial class EnvVarRowViewModel : ViewModelBase
{
    [ObservableProperty] private string _key = string.Empty;
    [ObservableProperty] private string _value = string.Empty;
}
