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

#pragma warning disable CA1001 // ViewModel lifecycle is managed by DI
public partial class SettingsViewModel : ViewModelBase
#pragma warning restore CA1001
{
    // Phase 148: the key from LLM_API_KEY while SOVRANT_ENV_OVERRIDE is on: shown locked, not saved.
    public Sovrant.Runtime.Config.EnvLock ApiKeyLock { get; } =
        Sovrant.Runtime.Config.EnvLock.ForCredential(Sovrant.Api.Auth.CredentialKeys.LlmApiKey);

    private readonly SovrantConfig _config;
    private readonly IPermissionModeAccessor _permissionModeAccessor;
    private readonly SidebarViewModel _sidebar;
    private readonly MutableAuthProvider _authProvider;
    private readonly IHttpClientFactory _httpFactory;
    private readonly IUserPreferenceStore _prefs;
    private readonly IProviderProfileStore _profileStore;
    private readonly ICredentialStore _credentials;
    private readonly ISmartRouter? _router;
    private readonly IWorkspaceService? _workspaceService;
    private readonly IWorkspaceSettingsStore? _wsSettings;
    private CancellationTokenSource? _autoSaveCts;
    private bool _initialized;
    private bool _suppressAutoSave;

    // Known base URLs per provider. These match the endpoints each provider
    // expects for OpenAI-compatible chat completions.
    internal static readonly Dictionary<string, string> ProviderBaseUrls = new(StringComparer.Ordinal)
    {
        ["OpenAI"] = "https://api.openai.com/v1",
        ["OpenRouter"] = "https://openrouter.ai/api/v1",
        ["DeepSeek"] = "https://api.deepseek.com/v1",
        ["Groq"] = "https://api.groq.com/openai/v1",
        ["Mistral"] = "https://api.mistral.ai/v1",
        ["Together AI"] = "https://api.together.xyz/v1",
        ["Ollama"] = Sovrant.Api.Config.CredentialConfig.OllamaPrefillBaseUrl(),
        ["LM Studio"] = "http://localhost:1234/v1",
        ["Google"] = "https://generativelanguage.googleapis.com/v1beta/openai",
        ["Azure OpenAI"] = "", // user must fill in their own endpoint
        ["Custom"] = "",       // user must fill in their own endpoint
    };

    // Static model lists — used as fallback when live /models fetch is unavailable.
    private static readonly Dictionary<string, string[]> StaticProviderModels = new(StringComparer.Ordinal)
    {
        ["OpenAI"] = ["gpt-5", "gpt-4.1", "gpt-4.1-mini", "gpt-4.1-nano", "gpt-4o", "gpt-4o-mini", "o4-mini", "o3", "o3-mini", "o1", "o1-mini"],
        ["DeepSeek"] = ["deepseek-chat", "deepseek-reasoner"],
        ["Groq"] = ["llama-3.3-70b-versatile", "llama-3.1-8b-instant", "mixtral-8x7b-32768", "gemma2-9b-it"],
        ["Mistral"] = ["mistral-large-latest", "mistral-medium-latest", "mistral-small-latest", "open-mixtral-8x22b"],
        ["Together AI"] = ["meta-llama/Llama-3.3-70B-Instruct-Turbo", "meta-llama/Meta-Llama-3.1-8B-Instruct-Turbo", "mistralai/Mixtral-8x7B-Instruct-v0.1", "Qwen/Qwen2.5-72B-Instruct-Turbo"],
        ["Google"] = ["gemini-2.5-pro", "gemini-2.5-flash", "gemini-2.0-flash", "gemini-2.0-flash-lite"],
        ["Azure OpenAI"] = ["gpt-4o", "gpt-4o-mini", "gpt-4.1"],
    };

    [ObservableProperty]
    private int _selectedTab;

    [ObservableProperty]
    private bool _isDarkMode = Application.Current?.RequestedThemeVariant == ThemeVariant.Dark;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApiKeyLabel))]
    [NotifyPropertyChangedFor(nameof(ApiKeyWatermark))]
    private string _selectedProvider = "OpenAI";

    [ObservableProperty]
    private string _apiKey = string.Empty;

    [ObservableProperty]
    private string _modelName = "gpt-4o";

    [ObservableProperty]
    private string _baseUrl = string.Empty;

    [ObservableProperty]
    private PermissionMode _permissionMode;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isLoadingModels;

    [ObservableProperty]
    private string _newProfileName = string.Empty;

    [ObservableProperty]
    private ProviderProfile? _selectedProfile;

    public ObservableCollection<string> AvailableModels { get; } = [];
    public ObservableCollection<ProviderProfile> SavedProfiles { get; } = [];
    public ObservableCollection<WorkspaceSelectItem> WorkspaceItems { get; } = [];
    private const string PersonalDefaultSetId = "__personal_default_set__";

    /// <summary>The person's own folders on disk.</summary>
    public FolderListViewModel? Folders { get; } = FolderListViewModel.ForPerson();

    public bool HasFolders => Folders is not null;

    /// <summary>What the person allowed for a chat or an hour.</summary>
    public RememberedApprovalsViewModel? Approvals { get; } = RememberedApprovalsViewModel.Create();

    public bool HasApprovals => Approvals is not null;

    public SettingsViewModel(SovrantConfig config, IPermissionModeAccessor permissionModeAccessor,
        SidebarViewModel sidebar, MutableAuthProvider authProvider, IHttpClientFactory httpFactory,
        IUserPreferenceStore prefs,
        IProviderProfileStore profileStore,
        ICredentialStore credentials,
        ISmartRouter? router = null,
        WebSearchOptions? webSearchOptions = null,
        IModelCapabilityRegistry? capabilities = null,
        IWorkspaceService? workspaceService = null,
        IWorkspaceSettingsStore? wsSettings = null)
    {
        _config = config;
        _permissionModeAccessor = permissionModeAccessor;
        _sidebar = sidebar;
        _authProvider = authProvider;
        _httpFactory = httpFactory;
        _prefs = prefs;
        _profileStore = profileStore;
        _credentials = credentials;
        _router = router;
        _workspaceService = workspaceService;
        _wsSettings = wsSettings;

        // Load current values from runtime config (already populated by
        // ApplyUserPreferencesAsync at boot).
        _modelName = config.Model;
        _apiKey = string.Empty; // Never pre-fill; user must enter or load a saved profile explicitly.
        _baseUrl = config.BaseUrl?.ToString() ?? string.Empty;
        _permissionMode = permissionModeAccessor.Mode;

        // Provider name + saved profile list need DB reads — fire and forget;
        // the UI will populate as the await chain completes.
        _selectedProvider = InferProviderFromBaseUrl(config.BaseUrl);
        _ = HydrateFromStoresAsync();

        _initialized = true;
    }

    internal async Task HydrateFromStoresAsync()
    {
        // Provider name is stored in user preferences when explicitly set.
        var savedProvider = await _prefs.GetAsync(App.SovrantUserId, UserPreferenceKeys.Provider);
        if (!string.IsNullOrEmpty(savedProvider))
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _suppressAutoSave = true;
                SelectedProvider = savedProvider;
                _suppressAutoSave = false;
            });
        }

        // Load connection mode from credential store.
        var runtimeMode = await _credentials.RetrieveAsync(CredentialKeys.RuntimeMode);
        var remoteUrl = await _credentials.RetrieveAsync(CredentialKeys.RemoteServerUrl);
        var isRemote = string.Equals(runtimeMode, "remote", StringComparison.OrdinalIgnoreCase);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            IsRemoteMode = isRemote;
            ConnectionServerUrl = remoteUrl ?? string.Empty;
        });

        await LoadProfilesAsync();

        // Re-apply any navigation-time provider override AFTER hydration so it isn't
        // overwritten by the saved-preference path above.
        if (_pendingProviderOverride is not null)
        {
            var pending = _pendingProviderOverride;
            _pendingProviderOverride = null;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _suppressAutoSave = true;
                SelectedProvider = pending;
                _suppressAutoSave = false;
            });
        }

        await Dispatcher.UIThread.InvokeAsync(() => _ = LoadModelsForProviderAsync(SelectedProvider));

        if (_workspaceService is not null)
        {
            try
            {
                var workspaces = await _workspaceService.ListAllAsync();
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    WorkspaceItems.Clear();
                    // Phase 148: team workspaces plus one entry for every personal workspace (the default
                    // set), not one per person. Nothing pre-selected: a new provider can cost money.
                    foreach (var ws in workspaces.Where(w => w.Type != Runtime.Workspaces.WorkspaceType.Personal))
                        WorkspaceItems.Add(new WorkspaceSelectItem { WorkspaceId = ws.WorkspaceId, Name = ws.Name, IsSelected = false });
                    WorkspaceItems.Add(new WorkspaceSelectItem { WorkspaceId = PersonalDefaultSetId, Name = "Personal workspaces (default set)", IsSelected = false });
                });
            }
            catch { /* workspaces unavailable — omit the picker */ }
        }
    }

    // ─── Save ──────────────────────────────────────────

    [RelayCommand]
    private async Task SaveAsync()
    {
        try
        {
            // Persist scalar prefs to the per-user store.
            await _prefs.SetAsync(App.SovrantUserId, UserPreferenceKeys.Provider, SelectedProvider);
            await _prefs.SetAsync(App.SovrantUserId, UserPreferenceKeys.Model, ModelName.Trim());
            await _prefs.SetAsync(App.SovrantUserId, UserPreferenceKeys.PermissionMode, PermissionMode.ToString());
            await _prefs.SetAsync(App.SovrantUserId, UserPreferenceKeys.Theme, Sovrant.Desktop.Adapters.ThemePreference.Format(IsDarkMode));

            if (!string.IsNullOrWhiteSpace(BaseUrl))
                await _prefs.SetAsync(App.SovrantUserId, UserPreferenceKeys.BaseUrl, BaseUrl.Trim());
            else
                await _prefs.DeleteAsync(App.SovrantUserId, UserPreferenceKeys.BaseUrl);

            // Secret never goes to the preference store. The MutableApiKeyAuthProvider
            // (server) and ApplyUserPreferencesAsync (boot path) both look up
            // CredentialKeys.LlmApiKey, so writing here keeps the running process
            // and the next boot in agreement.
            if (!string.IsNullOrWhiteSpace(ApiKey) && ApiKeyLock.IsEditable)
                await _credentials.StoreAsync(CredentialKeys.LlmApiKey, new string(ApiKey.Where(c => c < 128).ToArray()).Trim());

            // Hot-swap runtime config, env vars, and auth provider.
            _config.Model = ModelName.Trim();
            _config.PermissionMode = PermissionMode;

            if (!string.IsNullOrWhiteSpace(ApiKey))
            {
                _config.ApiKey = ApiKey.Trim();
                _authProvider.ApiKey = ApiKey.Trim();
            }

            if (!string.IsNullOrWhiteSpace(BaseUrl))
            {
                var parsedUrl = new Uri(BaseUrl.Trim());
                _config.BaseUrl = parsedUrl;
                _authProvider.BaseUrl = parsedUrl;
            }
            else
            {
                _config.BaseUrl = null;
                _authProvider.BaseUrl = null;
            }

            // Every profile (cloud or local) is served by the router's primary provider at its
            // own base URL (Phase 138), never Ollama by guesswork.
            if (_router is not null)
                await Sovrant.Api.Routing.ActiveProfileRouting.PinActiveProfileAsync(_router).ConfigureAwait(false);

            // Update sidebar display immediately.
            _sidebar.CurrentModel = SidebarViewModel.ShortenModelName(ModelName);
            _sidebar.CurrentProvider = SelectedProvider;
            _sidebar.IsConnected = !string.IsNullOrWhiteSpace(ApiKey);
            _sidebar.ConnectionStatus = !string.IsNullOrWhiteSpace(ApiKey) ? "Connected" : "No API key";

            StatusMessage = "Settings saved.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
    }

    /// <summary>
    /// Infers the correct provider from a model name so the base URL auto-switches.
    /// Returns null if the model doesn't clearly belong to a specific provider.
    /// </summary>
    private static string? InferProviderFromModelName(string model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return null;

        var m = model.Trim();

        // OpenRouter models use org/model format (e.g. "google/gemma-4-31b-it:free")
        if (m.Contains('/', StringComparison.Ordinal))
            return "OpenRouter";

        // OpenAI models
        if (m.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase) ||
            m.StartsWith("o1", StringComparison.OrdinalIgnoreCase) ||
            m.StartsWith("o3", StringComparison.OrdinalIgnoreCase) ||
            m.StartsWith("o4", StringComparison.OrdinalIgnoreCase) ||
            m.StartsWith("chatgpt", StringComparison.OrdinalIgnoreCase))
            return "OpenAI";

        // DeepSeek models
        if (m.StartsWith("deepseek", StringComparison.OrdinalIgnoreCase))
            return "DeepSeek";

        // Google Gemini models
        if (m.StartsWith("gemini", StringComparison.OrdinalIgnoreCase))
            return "Google";

        // Mistral models (without org/ prefix — those go to OpenRouter)
        if (m.StartsWith("mistral", StringComparison.OrdinalIgnoreCase) ||
            m.StartsWith("open-mixtral", StringComparison.OrdinalIgnoreCase))
            return "Mistral";

        return null;
    }

    private static string InferProviderFromBaseUrl(Uri? baseUrl)
    {
        var url = baseUrl?.ToString() ?? string.Empty;
        if (url.Contains("openrouter", StringComparison.OrdinalIgnoreCase)) return "OpenRouter";
        if (url.Contains("deepseek", StringComparison.OrdinalIgnoreCase)) return "DeepSeek";
        if (url.Contains("groq", StringComparison.OrdinalIgnoreCase)) return "Groq";
        if (url.Contains("mistral", StringComparison.OrdinalIgnoreCase)) return "Mistral";
        if (url.Contains("together", StringComparison.OrdinalIgnoreCase)) return "Together AI";
        if (url.Contains("localhost:11434", StringComparison.Ordinal)) return "Ollama";
        if (url.Contains("localhost:1234", StringComparison.Ordinal)) return "LM Studio";
        return "OpenAI";
    }

    public IReadOnlyList<string> Providers { get; } =
    [
        "OpenAI", "DeepSeek", "Groq", "Mistral", "Together AI",
        "Azure OpenAI", "Google", "OpenRouter", "Ollama", "LM Studio", "Custom"
    ];

    private string? _pendingProviderOverride;

    /// <summary>Called from navigation to pre-select a provider by name (case-insensitive).
    /// Stores a pending override so hydration cannot overwrite it.</summary>
    public void SelectProvider(string name)
    {
        var match = Providers.FirstOrDefault(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            _pendingProviderOverride = match;
            SelectedProvider = match;
        }
    }

    public IReadOnlyList<PermissionMode> PermissionModes { get; } =
    [
        PermissionMode.Default,
        PermissionMode.AcceptEdits,
        PermissionMode.BypassPermissions,
    ];

    /// <summary>Read-only view of the admin-managed max tokens setting.</summary>
    public int MaxOutputTokens => _config.MaxTokens;

    /// <summary>Read-only view of the admin-managed intent routing setting.</summary>
    public bool IntentRoutingEnabled => _router?.IntentRoutingEnabled ?? false;

    [RelayCommand]
    private async Task SaveConnectionAsync()
    {
        if (IsRemoteMode && string.IsNullOrWhiteSpace(ConnectionServerUrl))
        {
            ConnectionStatusMessage = "Please enter a server URL.";
            return;
        }

        if (IsRemoteMode && !Uri.TryCreate(ConnectionServerUrl.Trim(), UriKind.Absolute, out _))
        {
            ConnectionStatusMessage = "Please enter a valid URL (e.g. http://localhost:5200).";
            return;
        }

        try
        {
            if (IsRemoteMode)
            {
                await _credentials.StoreAsync(CredentialKeys.RuntimeMode, "remote");
                await _credentials.StoreAsync(CredentialKeys.RemoteServerUrl, ConnectionServerUrl.Trim());
            }
            else
            {
                await _credentials.StoreAsync(CredentialKeys.RuntimeMode, "local");
                await _credentials.DeleteAsync(CredentialKeys.RemoteServerUrl);
                await _credentials.DeleteAsync(CredentialKeys.RemoteApiToken);
            }

            ConnectionStatusMessage = "Saved. Restart the app to apply changes.";
            RestartRequired?.Invoke();
        }
        catch (Exception ex)
        {
            ConnectionStatusMessage = $"Save failed: {ex.Message}";
        }
    }

    [RelayCommand]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822")]
    private async Task LogoutAsync()
    {
        await App.LogoutAsync().ConfigureAwait(true);
    }
}
