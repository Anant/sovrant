using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Api.Ui;
using Sovrant.Tools.Help;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 160 — Help on Desktop. The words come from <see cref="HelpContent"/> (shared with Web). Three views: the home
/// (common tasks and topic cards), one topic, and "Read everything"; typing in the search box replaces whichever is showing.
/// </summary>
public sealed partial class HelpViewModel : ViewModelBase
{
    private readonly Func<bool> _isAdmin;

    private readonly BuiltInCatalog? _catalog;
    private readonly Action<string>? _useInChat;

    public HelpViewModel(Func<bool> isAdmin, BuiltInCatalog? catalog = null, Action<string>? useInChat = null)
    {
        _isAdmin = isAdmin;
        _catalog = catalog;
        _useInChat = useInChat;
        Reset();
    }

    /// <summary>Asks the shell to open the screen a how-to talks about, by page name.</summary>
    public event Action<string>? NavigateRequested;

    /// <summary>Asks the view to bring a topic into view in "Read everything".</summary>
    public event Action<HelpTopic>? JumpRequested;

    public ObservableCollection<HelpTopic> Topics { get; } = [];
    public ObservableCollection<HelpGroupRow> Groups { get; } = [];
    public ObservableCollection<HelpHit> Hits { get; } = [];
    public IReadOnlyList<HelpTask> Tasks { get; } = HelpContent.Tasks;

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private HelpTopic? _topic;
    [ObservableProperty] private bool _readAll;
    [ObservableProperty] private bool _isMember;

    // ── Built into Sovrant (Phase 169): what Sovrant ships, read only ─────────
    [ObservableProperty] private bool _isBuiltIn;
    [ObservableProperty] private string _builtInCount = string.Empty;
    public ObservableCollection<BuiltInTab> BuiltInTabs { get; } =
        [.. BuiltInCatalog.Sections.Select(s => new BuiltInTab(s.Section, s.Title))];
    public ObservableCollection<BuiltInRow> BuiltInRows { get; } = [];
    public bool HasBuiltIn => _catalog is not null;
    public bool ShowsHero => IsNotTopic && !IsBuiltIn;

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);
    public bool IsTopic => Topic is not null;
    public bool IsNotTopic => Topic is null;
    public bool IsHome => !IsTopic && !IsSearching && !ReadAll && !IsBuiltIn;
    public bool IsReadingAll => !IsTopic && !IsSearching && ReadAll;
    public bool IsTopicsView => !ReadAll;
    public bool HasNoHits => IsSearching && Hits.Count == 0;
    public string HitsText => Hits.Count == 1 ? "1 result" : $"{Hits.Count} results";
    public string NoHitsText => $"Nothing matches “{SearchText}”. Try fewer words, or clear the search.";

    /// <summary>Back to the home, with the topics the signed-in person may see (called on every visit, so a change of user is picked up).</summary>
    public void Reset()
    {
        var admin = _isAdmin();
        IsMember = !admin;
        Topics.Clear();
        foreach (var t in HelpContent.Topics(HelpSurface.Desktop, admin)) Topics.Add(t);
        Groups.Clear();
        foreach (var g in Topics.GroupBy(t => t.Group)) Groups.Add(new HelpGroupRow(g.Key, g.ToList()));
        SearchText = string.Empty;
        Topic = null;
        ReadAll = false;
        IsBuiltIn = false;
        Changed();
    }

    partial void OnSearchTextChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value)) IsBuiltIn = false;
        Hits.Clear();
        foreach (var hit in HelpContent.Search(HelpSurface.Desktop, _isAdmin(), value)) Hits.Add(hit);
        Changed();
    }

    partial void OnTopicChanged(HelpTopic? value) => Changed();
    partial void OnReadAllChanged(bool value) => Changed();
    partial void OnIsBuiltInChanged(bool value) => Changed();

    private void Changed()
    {
        foreach (var name in new[] { nameof(IsSearching), nameof(IsTopic), nameof(IsNotTopic), nameof(IsHome), nameof(IsReadingAll),
                     nameof(IsTopicsView), nameof(ShowsHero), nameof(HasNoHits), nameof(HitsText), nameof(NoHitsText) })
            OnPropertyChanged(name);
    }

    [RelayCommand]
    private Task OpenBuiltIn() => ShowSectionAsync(BuiltInSection.Skills);

    [RelayCommand]
    private Task ShowBuiltInTab(BuiltInTab? tab) => tab is null ? Task.CompletedTask : ShowSectionAsync(tab.Section);

    /// <summary>Opens "Built into Sovrant" on one tab.</summary>
    public async Task ShowSectionAsync(BuiltInSection section)
    {
        if (_catalog is null) return;
        SearchText = string.Empty;
        Topic = null;
        ReadAll = false;
        IsBuiltIn = true;
        foreach (var t in BuiltInTabs) t.IsSelected = t.Section == section;
        BuiltInRows.Clear();
        BuiltInCount = string.Empty;

        var items = await _catalog.ListAsync(section).ConfigureAwait(true);
        if (!BuiltInTabs.Any(t => t.Section == section && t.IsSelected)) return; // another tab was picked meanwhile
        BuiltInRows.Clear();
        foreach (var item in items) BuiltInRows.Add(new BuiltInRow(item));
        BuiltInCount = BuiltInCatalog.CountText(section, items.Count).ToUpperInvariant();
    }

    [RelayCommand]
    private void UseInChat(BuiltInRow? row)
    {
        if (row?.Item.ChatSeed is { } seed) _useInChat?.Invoke(seed);
    }

    [RelayCommand]
    private void OpenTopic(string? topicId)
    {
        if (Topics.FirstOrDefault(t => t.Id == topicId) is not { } found) return;
        IsBuiltIn = false;
        SearchText = string.Empty;
        Topic = found;
    }

    [RelayCommand]
    private void ShowTopics()
    {
        IsBuiltIn = false;
        SearchText = string.Empty;
        Topic = null;
        ReadAll = false;
    }

    [RelayCommand]
    private void ShowEverything()
    {
        IsBuiltIn = false;
        SearchText = string.Empty;
        Topic = null;
        ReadAll = true;
    }

    [RelayCommand]
    private void Jump(HelpTopic? topic) { if (topic is not null) JumpRequested?.Invoke(topic); }

    [RelayCommand]
    private void Go(HelpHowTo? howTo)
    {
        if (howTo?.Target is not { } target) return;
        if (target == HelpTarget.BuiltIn) OpenBuiltInCommand.Execute(null);
        else NavigateRequested?.Invoke(PageFor(target));
    }

    /// <summary>The page name <see cref="MainViewModel"/> routes for a target.</summary>
    public static string PageFor(HelpTarget target) => target switch
    {
        HelpTarget.Home => "Dashboard",
        HelpTarget.Activity => "History",
        HelpTarget.Providers => "AdminProviders",
        HelpTarget.Workspaces => "AdminWorkspaces",
        HelpTarget.PlatformIntegrations => "AdminPlatformIntegrations",
        HelpTarget.Users => "Admin",
        _ => target.ToString(),
    };
}

/// <summary>One tab of "Built into Sovrant".</summary>
public sealed partial class BuiltInTab(BuiltInSection section, string title) : ObservableObject
{
    public BuiltInSection Section { get; } = section;
    public string Title { get; } = title;
    [ObservableProperty] private bool _isSelected;
}

/// <summary>One shipped item: "Read" opens its text underneath.</summary>
public sealed partial class BuiltInRow(BuiltInItem item) : ObservableObject
{
    public BuiltInItem Item { get; } = item;
    public bool CanUseInChat => Item.ChatSeed is not null;
    public bool HasCommand => !string.IsNullOrEmpty(Item.Command);

    [ObservableProperty] private bool _isOpen;
    public string ReadLabel => IsOpen ? "Close" : "Read";

    // Markdown is only laid out once the row is opened: there are dozens of rows.
    public string? OpenText => IsOpen ? Item.Text : null;

    [RelayCommand]
    private void Read() => IsOpen = !IsOpen;

    partial void OnIsOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(ReadLabel));
        OnPropertyChanged(nameof(OpenText));
    }
}

/// <summary>A heading on the Help home and the topic cards under it.</summary>
public sealed record HelpGroupRow(string Title, IReadOnlyList<HelpTopic> Topics);
