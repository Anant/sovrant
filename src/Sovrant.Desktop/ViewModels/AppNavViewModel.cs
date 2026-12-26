using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Api.Ui;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 135 — the Desktop app sidebar's nav, mirroring Web's AppNavModel:
/// Dashboard / Chat / Projects are plain links; Knowledge / Agents / Admin are
/// collapsible sections in the expanded rail (one open at a time, the current
/// page's group by default) and flyouts in the collapsed rail.
/// </summary>
public partial class AppNavViewModel : ViewModelBase
{
    private sealed record Item(string Label, string Page, string? Section = null);
    private sealed record Group(string Key, string Label, string IconName, IReadOnlyList<Item> Items, bool AdminOnly = false)
    {
        public bool IsCollapsible => Items.Count > 1;
    }

    private static readonly IReadOnlyList<Group> s_groups =
    [
        new("dashboard", "Home", IconNames.Dashboard, [new("Home", "Dashboard")]),
        new("chat", "Chat", IconNames.Chat, [new("Chat", "Chat")]),
        new("workspace", "Projects", IconNames.Projects, [new("Projects", "Projects")]),
        new("agents", "Agents", IconNames.Agents,
            [new("Agents", "Agents"), new("Orchestration", "Orchestration"), new("Workflows", "Workflows")]),
        new("knowledge", "Knowledge", IconNames.Knowledge,
        [
            new("Library", "Library"), new("Code Templates", "Guidelines"), new("Documents", "Documents"),
            new("Memory", "Memory"), new("Skills", "Skills"), new("Tools", "Tools"),
        ]),
        new("artifacts", "Artifacts", IconNames.Folder, [new("Artifacts", "Artifacts")]),
        new("help", "Help", IconNames.Help, [new("Help", "Help")]),
        new("admin", "Admin", IconNames.Admin,
        [
            new("Command Center", "CommandCenter", "Overview"),
            new("Users", "Admin", "Access"), new("Workspaces", "AdminWorkspaces"), new("Providers", "AdminProviders"),
            new("Governance", "Governance", "Safety"), new("Trust Boundary", "TrustBoundary"),
            new("Diagnostics", "Diagnostics", "System"), new("Platform Integrations", "AdminPlatformIntegrations"),
            new("System Integrations", "AdminSystemIntegrations"),
        ], AdminOnly: true),
    ];

    /// <summary>The rail group a page belongs to ("knowledge" for "Skills"), or null.</summary>
    public static string? GroupForPage(string page) => s_groups.FirstOrDefault(g => g.Items.Any(i => i.Page == page))?.Key;

    private readonly MainViewModel _main;

    // null = auto (the current page's group is open); "" = none; otherwise a group key.
    private string? _openOverride;

    // Agents mode's "Studio" row has a sub-menu (Agents, Orchestration, Workflows). null = auto (open while on one of those
    // pages); otherwise what the chevron last set.
    private bool? _agentMenuOverride;

    public AppNavViewModel(MainViewModel main)
    {
        _main = main;
        _main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.SelectedGroup) or nameof(MainViewModel.IsAdmin) or nameof(MainViewModel.NavMode))
                Rebuild();
        };
        _main.Sidebar.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SidebarViewModel.SelectedNavItem))
            {
                _openOverride = null; // navigating opens the new page's group
                _agentMenuOverride = null;
                Rebuild();
            }
        };
        Rebuild();
    }

    /// <summary>Expanded rail: group headers, Admin's section labels, and the open group's pages, flattened.</summary>
    public ObservableCollection<AppNavRowViewModel> Rows { get; } = [];

    /// <summary>Phase 149 - Agents mode's "Agent sessions", grouped by status.</summary>
    public AgentSessionsViewModel AgentSessions { get; } = new();

    /// <summary>Rebuilds the rows (the Chat | Agents toggle changed).</summary>
    public void Refresh() => Rebuild();

    /// <summary>Collapsed rail: one entry per group, each with its flyout items.</summary>
    public ObservableCollection<AppNavRowViewModel> Groups { get; } = [];

    private string? CurrentGroupKey
    {
        get
        {
            var page = _main.Sidebar.SelectedNavItem;
            var byPage = s_groups.FirstOrDefault(g => g.Items.Any(i => i.Page == page))?.Key;
            return _main.SelectedGroup is "dashboard" or "chat" ? _main.SelectedGroup : byPage ?? _main.SelectedGroup;
        }
    }

    private string? OpenKey => _openOverride is null ? CurrentGroupKey : (_openOverride.Length == 0 ? null : _openOverride);

    /// <summary>"New chat", or in Agents mode "Studio" for everyone (the row folds Agents, Orchestration and Workflows; only admins see the create button on the Library page).</summary>
    private static string NewRowLabel(bool agentsMode) => !agentsMode ? "New chat" : "Studio";

    private void Rebuild()
    {
        var current = CurrentGroupKey;
        var open = OpenKey;
        var page = _main.Sidebar.SelectedNavItem;
        var visible = s_groups.Where(g => !g.AdminOnly || _main.IsAdmin).ToList();

        Rows.Clear();
        // Phase 149: Home, then "New chat" / "Studio" (by the Chat | Agents toggle), Knowledge, Admin. Chat, Agents and
        // Projects are not nav groups in the expanded rail: the toggle and the sidebar tree replace them.
        foreach (var g in visible.Where(g => g.Key is not ("chat" or "agents" or "workspace")))
        {
            var isOpen = g.IsCollapsible && g.Key == open;
            Rows.Add(AppNavRowViewModel.ForGroup(g.Key, g.Label, g.IconName, g.IsCollapsible, isOpen,
                isActive: g.Key == current && !isOpen));
            if (g.Key == "dashboard")
            {
                var inAgents = _main.IsAgentsMode;
                // In Agents mode this row also opens a sub-menu: Agents, Orchestration, Workflows (the chevron toggles it).
                var menuOpen = inAgents && AgentMenuOpen(page);
                Rows.Add(AppNavRowViewModel.ForGroup("new", NewRowLabel(inAgents), inAgents ? IconNames.Agents : IconNames.Compose, false, menuOpen,
                    isActive: false, shortcut: inAgents ? null : "Ctrl N", hasSubmenu: inAgents));
                if (menuOpen)
                    foreach (var item in s_groups.First(x => x.Key == "agents").Items)
                        Rows.Add(AppNavRowViewModel.ForItem("agents", item.Label, item.Page, isActive: item.Page == page));
            }
            if (!isOpen)
                continue;
            foreach (var item in g.Items)
            {
                if (item.Section is not null)
                    Rows.Add(AppNavRowViewModel.ForSection(item.Section));
                Rows.Add(AppNavRowViewModel.ForItem(g.Key, item.Label, item.Page, isActive: item.Page == page));
            }
        }

        // Agents mode lists agent sessions (the agent pages are the Studio row's sub-menu).
        if (_main.IsAgentsMode)
            _ = AgentSessions.RefreshAsync();

        // Phase 149: the collapsed rail mirrors the expanded one - mode switch, Home, New chat, Knowledge, Help, Admin, then
        // Projects and Recent (Agent pages and Agent sessions in Agents mode).
        Groups.Clear();
        var agentsMode = _main.IsAgentsMode;
        Groups.Add(AppNavRowViewModel.ForGroup("mode", agentsMode ? "Switch to Chat" : "Switch to Agents",
            agentsMode ? IconNames.Chat : IconNames.Agents, false, false, false));
        Groups.Add(AppNavRowViewModel.ForGroup("dashboard", "Home", IconNames.Dashboard, false, false, current == "dashboard"));
        var newRow = AppNavRowViewModel.ForGroup("new", NewRowLabel(agentsMode), agentsMode ? IconNames.Agents : IconNames.Compose, false, false, false);
        if (agentsMode)
            foreach (var item in s_groups.First(x => x.Key == "agents").Items)
                newRow.FlyoutItems.Add(AppNavRowViewModel.ForItem("agents", item.Label, item.Page, item.Page == page));
        Groups.Add(newRow);
        // Phase 160: Help is a plain icon (no flyout), between Knowledge and Admin.
        foreach (var g in visible.Where(g => g.Key is "knowledge" or "artifacts" or "help" or "admin"))
            Groups.Add(g.IsCollapsible
                ? FlyoutGroup(g, g.Label, page, current)
                : AppNavRowViewModel.ForGroup(g.Key, g.Label, g.IconName, false, false, g.Key == current));
        Groups.Add(AppNavRowViewModel.ForGroup("sep", string.Empty, IconNames.Dashboard, false, false, false));
        if (agentsMode)
        {
            var sessions = AppNavRowViewModel.ForGroup("sessions", "Agent sessions", IconNames.Chat, false, false, false);
            sessions.FlyoutItems.Add(AppNavRowViewModel.ForItem("agents", "Workflows", "Workflows", page == "Workflows"));
            Groups.Add(sessions);
        }
        else
        {
            Groups.Add(AppNavRowViewModel.ForGroup("workspace", "Projects", IconNames.Projects, false, false, current == "workspace"));
            Groups.Add(AppNavRowViewModel.ForGroup("chat", "Recent conversations", IconNames.Chat, false, false, current == "chat"));
        }
    }

    private bool AgentMenuOpen(string? page) => _agentMenuOverride ?? s_groups.First(g => g.Key == "agents").Items.Any(i => i.Page == page);

    /// <summary>The Studio row's sub-menu toggle: shows or hides Agents, Orchestration and Workflows.</summary>
    [RelayCommand]
    private void ToggleAgentMenu()
    {
        _agentMenuOverride = !AgentMenuOpen(_main.Sidebar.SelectedNavItem);
        Rebuild();
    }

    private static AppNavRowViewModel FlyoutGroup(Group g, string label, string? page, string? current)
    {
        var row = AppNavRowViewModel.ForGroup(g.Key, label, g.IconName, g.IsCollapsible, false, g.Key == current);
        foreach (var item in g.Items)
        {
            if (item.Section is not null)
                row.FlyoutItems.Add(AppNavRowViewModel.ForSection(item.Section));
            row.FlyoutItems.Add(AppNavRowViewModel.ForItem(g.Key, item.Label, item.Page, item.Page == page));
        }
        return row;
    }

    /// <summary>Activates a row: toggles a section, follows a plain group link, or opens a page.</summary>
    [RelayCommand]
    private void Activate(AppNavRowViewModel row)
    {
        switch (row.Kind)
        {
            case AppNavRowKind.Group when row.GroupKey == "new" && row.HasSubmenu:
                // Agents mode: the whole Studio row folds Agents, Orchestration and Workflows (create an agent from the Agents page).
                ToggleAgentMenu();
                break;
            case AppNavRowKind.Group when row.IsCollapsible:
                _openOverride = OpenKey == row.GroupKey ? string.Empty : row.GroupKey;
                Rebuild();
                break;
            case AppNavRowKind.Group when row.GroupKey == "mode":
                _main.SelectGroupCommand.Execute(_main.IsAgentsMode ? "chat" : "agents");
                break;
            case AppNavRowKind.Group when row.GroupKey == "new":
                // New chat starts a fresh conversation in the selected project; Studio folds its sub-menu.
                _main.SelectGroupCommand.Execute(_main.IsAgentsMode ? "agents" : "chat");
                break;
            case AppNavRowKind.Group:
                _main.SelectGroupCommand.Execute(row.GroupKey);
                break;
            case AppNavRowKind.Item:
                _main.SelectedGroup = row.GroupKey;
                _main.Sidebar.NavigateCommand.Execute(row.Page);
                break;
        }
    }
}

public enum AppNavRowKind
{
    Group,
    Section,
    Item,
}

/// <summary>One row of the Desktop app nav (group header, section label, or page).</summary>
public partial class AppNavRowViewModel : ViewModelBase
{
    public AppNavRowKind Kind { get; private init; }
    public string GroupKey { get; private init; } = string.Empty;
    public string Label { get; private init; } = string.Empty;
    public string? Page { get; private init; }
    /// <summary>An <see cref="IconNames"/> value (group rows only).</summary>
    public string? IconName { get; private init; }
    public bool IsCollapsible { get; private init; }
    /// <summary>Whether the row shows a chevron: collapsible groups, and the Agents-mode New agent row (its sub-menu).</summary>
    public bool ShowsChevron => IsCollapsible || HasSubmenu;
    public bool IsOpen { get; private init; }
    public bool IsActive { get; private init; }
    /// <summary>Keyboard shortcut shown at the row's right edge, if any.</summary>
    public string? Shortcut { get; private init; }
    public bool HasShortcut => Shortcut is not null;

    public bool IsGroup => Kind == AppNavRowKind.Group;
    public bool IsSection => Kind == AppNavRowKind.Section;
    public bool IsItem => Kind == AppNavRowKind.Item;
    public bool IsChatGroup => IsGroup && GroupKey == "chat";
    /// <summary>Phase 149 - the collapsed Projects icon's flyout lists projects (the Projects group key is "workspace").</summary>
    public bool IsSeparator => IsGroup && GroupKey == "sep";
    public bool IsSessionsGroup => IsGroup && GroupKey == "sessions";
    public bool IsProjectsGroup => IsGroup && GroupKey == "workspace";

    /// <summary>Collapsed rail: whether clicking the icon opens a flyout (multi-page groups and Chat).</summary>
    public bool HasFlyout => IsCollapsible || IsChatGroup || IsProjectsGroup || IsSessionsGroup || FlyoutItems.Count > 0;
    public double ChevronAngle => IsOpen ? 90 : 0;

    /// <summary>Collapsed rail only: the group's pages (and Admin's section labels).</summary>
    public ObservableCollection<AppNavRowViewModel> FlyoutItems { get; } = [];
    public bool HasFlyoutItems => IsCollapsible || FlyoutItems.Count > 0;

    /// <summary>True for the Agents-mode Studio row: clicking it folds a sub-menu (Agents, Orchestration, Workflows).</summary>
    public bool HasSubmenu { get; private init; }

    public static AppNavRowViewModel ForGroup(string key, string label, string iconName, bool collapsible, bool open, bool isActive, string? shortcut = null, bool hasSubmenu = false) =>
        new() { Kind = AppNavRowKind.Group, GroupKey = key, Label = label, IconName = iconName, IsCollapsible = collapsible, IsOpen = open, IsActive = isActive, Shortcut = shortcut, HasSubmenu = hasSubmenu };

    public static AppNavRowViewModel ForSection(string label) =>
        new() { Kind = AppNavRowKind.Section, Label = label.ToUpperInvariant() };

    public static AppNavRowViewModel ForItem(string groupKey, string label, string page, bool isActive) =>
        new() { Kind = AppNavRowKind.Item, GroupKey = groupKey, Label = label, Page = page, IsActive = isActive };
}
