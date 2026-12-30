using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Api.Auth;
using Sovrant.Api.Capabilities;
using Sovrant.Api.Config;
using Sovrant.Api.Routing;
using Sovrant.Desktop.Adapters;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Workspaces;
using RuntimeProfile = Sovrant.Runtime.Providers.ProviderProfile;

namespace Sovrant.Desktop.ViewModels;

public partial class ProviderProfile : ViewModelBase
{
    /// <summary>Stable id used as the row key in <c>provider_profiles</c>.</summary>
    public string ProfileId { get; set; } = string.Empty;

    /// <summary>Lookup key used by the credential store for this profile's API key.</summary>
    public string CredentialId { get; set; } = string.Empty;

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _provider = string.Empty;
    [ObservableProperty] private string _model = string.Empty;
    [ObservableProperty] private string _apiKey = string.Empty;
    [ObservableProperty] private string _baseUrl = string.Empty;
    [ObservableProperty] private int _maxTokens = 32000;

    // Set while connected to a server, which keeps the key and says where the provider is available.
    public bool HasKey { get; set; }
    public IReadOnlyList<string> TeamWorkspaceIds { get; set; } = [];
    public bool InDefaultSet { get; set; }
}

public partial class WorkspaceSelectItem : ViewModelBase
{
    public string WorkspaceId { get; set; } = string.Empty;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private bool _isSelected;
}
