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

public partial class IntegrationsViewModel : ViewModelBase
{
    private const string PersonalDefaultSetId = "__personal_default_set__";
    private readonly IMcpServerStore _serverStore;
    private readonly McpClientRegistry _clientRegistry;
    private readonly McpToolRegistrar _registrar;
    private readonly McpOAuthService _oauthService;
    private readonly IMcpTrustRuleStore _trustRuleStore;
    private readonly IWorkspaceService _workspaceSvc;
    private readonly IPrincipalAccessor _principal;
    private readonly ActiveContextViewModel? _activeContext;
    private readonly IWorkspaceSettingsStore? _wsSettings;
    private string? _workspaceId;

    // ── Tab ──────────────────────────────────────────────────────────────────
    /// <summary>"gallery" | "connected"</summary>
    [ObservableProperty]
    private string _activeTab = "connected";

    // ── Drawer (Phase 153): the detail opens beside the card grid, as on every other screen ─────────
    /// <summary>True while the "Add MCP server" form is showing in the drawer (Connected tab, nothing selected).</summary>
    [ObservableProperty]
    private bool _isAddOpen;

    public bool IsDrawerOpen =>
        (ActiveTab == "gallery" && SelectedCatalogEntry is not null)
        || (ActiveTab == "connected" && (SelectedServer is not null || IsAddOpen));

    public string DrawerTitle =>
        ActiveTab == "gallery" ? SelectedCatalogEntry?.Name ?? string.Empty
        : SelectedServer is not null ? SelectedServer.Name
        : "Add MCP server";

    public string DrawerSubtitle =>
        ActiveTab == "gallery" ? SelectedCatalogEntry?.Category ?? string.Empty
        : SelectedServer is not null ? "MCP server"
        : "Connect any MCP server";

    private void RefreshDrawerState()
    {
        OnPropertyChanged(nameof(IsDrawerOpen));
        OnPropertyChanged(nameof(DrawerTitle));
        OnPropertyChanged(nameof(DrawerSubtitle));
    }

    partial void OnActiveTabChanged(string value) => RefreshDrawerState();
    partial void OnSelectedCatalogEntryChanged(CatalogEntryViewModel? value) => RefreshDrawerState();
    partial void OnIsAddOpenChanged(bool value) => RefreshDrawerState();

    [RelayCommand]
    private void OpenAdd()
    {
        ActiveTab = "connected";
        SelectedCatalogEntry = null;
        SelectedGroupVariants = null;
        SelectedServer = null;
        StatusMessage = string.Empty;
        IsAddOpen = true;
    }

    [RelayCommand]
    private void CloseDrawer()
    {
        SelectedCatalogEntry = null;
        SelectedGroupVariants = null;
        SelectedGroupTabIndex = 0;
        SelectedServer = null;
        IsAddOpen = false;
        StatusMessage = string.Empty;
    }

    // ── Connected tab ────────────────────────────────────────────────────────
    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private McpServerItem? _selectedServer;

    // Phase 139 — live connection status (background reconnects) while the page is shown.
    private readonly McpServerStatusRegistry? _mcpStatus;
    private Avalonia.Threading.DispatcherTimer? _retryTick;

    /// <summary>Called by the view when it's shown: follow status changes and tick "Next attempt in …".</summary>
    public void StartWatchingStatus()
    {
        if (_mcpStatus is null || _retryTick is not null) return;
        _mcpStatus.Changed += OnMcpStatusChanged;
        _retryTick = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _retryTick.Tick += (_, _) => SelectedServer?.RefreshRetryNote();
        _retryTick.Start();
    }

    /// <summary>Called by the view when it's hidden.</summary>
    public void StopWatchingStatus()
    {
        if (_mcpStatus is not null) _mcpStatus.Changed -= OnMcpStatusChanged;
        _retryTick?.Stop();
        _retryTick = null;
    }

    private void OnMcpStatusChanged(object? sender, McpServerStatusChangedEventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyStatus(e.Name));

    /// <summary>Updates one server row in place (keeps the selection) from the registries.</summary>
    private void ApplyStatus(string name)
    {
        var item = _allServers.FirstOrDefault(s => s.Name == name);
        if (item is null) return;
        item.Status = _mcpStatus?.Get(name);
        item.IsConnected = _clientRegistry.Clients.ContainsKey(name);
        var tools = _clientRegistry.ToolToServer.Where(kv => kv.Value == name).Select(kv => kv.Key)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        item.ToolCount = tools.Count;
        item.ToolNames.Clear();
        foreach (var t in tools) item.ToolNames.Add(t);
        item.Markdown = BuildServerMarkdown(item);
        if (ReferenceEquals(item, SelectedServer))
            OnPropertyChanged(nameof(SelectedServer));
        if (_activeContext is not null)
            _ = _activeContext.RefreshMcpServersAsync();
    }

    /// <summary>Retry now / Retry: connect immediately with the stored config (never throws).</summary>
    [RelayCommand]
    private async Task RetryServerAsync(McpServerItem? server)
    {
        server ??= SelectedServer;
        if (server is null) return;
        var stored = await _serverStore.GetAllAsync().ConfigureAwait(true);
        if (!stored.TryGetValue(server.Name, out var config)) return;
        server.IsRetrying = true;
        try
        {
            var result = await _registrar.RetryAsync(server.Name, config).ConfigureAwait(true);
            StatusMessage = result.State == McpServerState.Connected ? $"Connected to '{server.Name}'." : string.Empty;
        }
        finally
        {
            server.IsRetrying = false;
        }
        ApplyStatus(server.Name);
    }

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private string _newServerName = string.Empty;

    [ObservableProperty]
    private string _newServerCommand = string.Empty;

    [ObservableProperty]
    private string _newServerArgs = string.Empty;

    [ObservableProperty]
    private string _newServerUrl = string.Empty;

    [ObservableProperty]
    private string _newServerBearer = string.Empty;

    [ObservableProperty]
    private string _newServerHeadersJson = string.Empty;

    [ObservableProperty]
    private string _newServerJson = string.Empty;

    [ObservableProperty]
    private string _newServerEnvVars = string.Empty;

    /// <summary>"json" | "stdio" | "http"</summary>
    [ObservableProperty]
    private string _addMode = "json";

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    private readonly List<McpServerItem> _allServers = [];
    public ObservableCollection<McpServerItem> FilteredServers { get; } = [];

    // ── Gallery tab ──────────────────────────────────────────────────────────
    [ObservableProperty]
    private CatalogEntryViewModel? _selectedCatalogEntry;

    [ObservableProperty]
    private string _galleryApiKey = string.Empty;

    [ObservableProperty]
    private string _galleryUrl = string.Empty;

    [ObservableProperty]
    private bool _isGalleryConnecting;

    [ObservableProperty]
    private bool _isOAuthWaiting;

    [ObservableProperty]
    private string _galleryClientId = string.Empty;

    // Trust rules form state
    [ObservableProperty]
    private string _newRulePattern = string.Empty;

    [ObservableProperty]
    private string _newRuleAction = "RequireConfirmation";

    [ObservableProperty]
    private string _newRuleReason = string.Empty;

    // Workspace enablement picker for the Add form
    public ObservableCollection<WorkspaceToggleItem> AddWorkspaceToggles { get; } = [];

    // All catalog entries (for lookup)
    public ObservableCollection<CatalogEntryViewModel> CatalogEntries { get; } = [];

    // Deduplicated gallery list — one card per group
    public ObservableCollection<CatalogEntryViewModel> GalleryDisplayEntries { get; } = [];

    // Variants for the currently selected group (null = single entry, not grouped)
    [ObservableProperty]
    private List<CatalogEntryViewModel>? _selectedGroupVariants;

    [ObservableProperty]
    private int _selectedGroupTabIndex;

    public bool HasGroupTabs => SelectedGroupVariants?.Count > 1;
    public string GroupTab0Label => SelectedGroupVariants?.Count > 0 ? (SelectedGroupVariants[0].TabLabel ?? SelectedGroupVariants[0].Name) : string.Empty;
    public string GroupTab1Label => SelectedGroupVariants?.Count > 1 ? (SelectedGroupVariants[1].TabLabel ?? SelectedGroupVariants[1].Name) : string.Empty;
    public bool IsGroupTab0Active => SelectedGroupTabIndex == 0;
    public bool IsGroupTab1Active => SelectedGroupTabIndex == 1;
    public string ActiveGroupTab => SelectedGroupTabIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public IntegrationsViewModel(
        IMcpServerStore serverStore,
        McpClientRegistry clientRegistry,
        McpToolRegistrar registrar,
        McpOAuthService oauthService,
        IMcpTrustRuleStore trustRuleStore,
        IWorkspaceService workspaceSvc,
        IPrincipalAccessor principal,
        ActiveContextViewModel? activeContext = null,
        IWorkspaceSettingsStore? wsSettings = null,
        McpServerStatusRegistry? mcpStatus = null)
    {
        _mcpStatus = mcpStatus;
        _serverStore = serverStore;
        _clientRegistry = clientRegistry;
        _registrar = registrar;
        _oauthService = oauthService;
        _trustRuleStore = trustRuleStore;
        _workspaceSvc = workspaceSvc;
        _principal = principal;
        _activeContext = activeContext;
        _wsSettings = wsSettings;

        var seenGroups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in IntegrationCatalog.All)
        {
            var vm = new CatalogEntryViewModel(entry);
            CatalogEntries.Add(vm);
            var groupKey = entry.GroupName ?? entry.Id;
            if (seenGroups.Add(groupKey))
                GalleryDisplayEntries.Add(vm);
        }

        _ = InitAsync();
    }

    private async Task InitAsync()
    {
        var uid = _principal.UserId;
        if (uid is not null)
        {
            var ws = await _workspaceSvc.GetPersonalAsync(uid).ConfigureAwait(true);
            _workspaceId = ws?.WorkspaceId;
        }

        // Phase 148: team workspaces plus one choice for every personal workspace (the default set),
        // not one per person. Nothing ticked by default.
        var allWs = await _workspaceSvc.ListAllAsync().ConfigureAwait(true);
        AddWorkspaceToggles.Clear();
        foreach (var ws in allWs.Where(w => w.Type != WorkspaceType.Personal).OrderBy(w => w.Name, StringComparer.Ordinal))
            AddWorkspaceToggles.Add(new WorkspaceToggleItem { WorkspaceId = ws.WorkspaceId, Name = ws.Name });
        AddWorkspaceToggles.Add(new WorkspaceToggleItem { WorkspaceId = PersonalDefaultSetId, Name = "Personal workspaces (default set)" });

        await LoadServersAsync().ConfigureAwait(true);
    }

    // ── Tab commands ─────────────────────────────────────────────────────────
    [RelayCommand]
    private void SwitchTab(string tab)
    {
        ActiveTab = tab;
        SelectedCatalogEntry = null;
        SelectedGroupVariants = null;
        SelectedGroupTabIndex = 0;
        SelectedServer = null;
        IsAddOpen = false;
        StatusMessage = string.Empty;
    }

    partial void OnSelectedGroupTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsGroupTab0Active));
        OnPropertyChanged(nameof(IsGroupTab1Active));
        OnPropertyChanged(nameof(ActiveGroupTab));
    }

    partial void OnSelectedGroupVariantsChanged(List<CatalogEntryViewModel>? value)
    {
        OnPropertyChanged(nameof(HasGroupTabs));
        OnPropertyChanged(nameof(GroupTab0Label));
        OnPropertyChanged(nameof(GroupTab1Label));
        OnPropertyChanged(nameof(IsGroupTab0Active));
        OnPropertyChanged(nameof(IsGroupTab1Active));
    }
}
