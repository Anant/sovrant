using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Api.Ui;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 160 — Help on Desktop. The words come from <see cref="HelpContent"/> (shared with Web). Three views: the home
/// (common tasks and topic cards), one topic, and "Read everything"; typing in the search box replaces whichever is showing.
/// </summary>
public sealed partial class HelpViewModel : ViewModelBase
{
    private readonly Func<bool> _isAdmin;

    public HelpViewModel(Func<bool> isAdmin)
    {
        _isAdmin = isAdmin;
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

    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);
    public bool IsTopic => Topic is not null;
    public bool IsNotTopic => Topic is null;
    public bool IsHome => !IsTopic && !IsSearching && !ReadAll;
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
        Changed();
    }

    partial void OnSearchTextChanged(string value)
    {
        Hits.Clear();
        foreach (var hit in HelpContent.Search(HelpSurface.Desktop, _isAdmin(), value)) Hits.Add(hit);
        Changed();
    }

    partial void OnTopicChanged(HelpTopic? value) => Changed();
    partial void OnReadAllChanged(bool value) => Changed();

    private void Changed()
    {
        foreach (var name in new[] { nameof(IsSearching), nameof(IsTopic), nameof(IsNotTopic), nameof(IsHome), nameof(IsReadingAll),
                     nameof(IsTopicsView), nameof(HasNoHits), nameof(HitsText), nameof(NoHitsText) })
            OnPropertyChanged(name);
    }

    [RelayCommand]
    private void OpenTopic(string? topicId)
    {
        if (Topics.FirstOrDefault(t => t.Id == topicId) is not { } found) return;
        SearchText = string.Empty;
        Topic = found;
    }

    [RelayCommand]
    private void ShowTopics()
    {
        SearchText = string.Empty;
        Topic = null;
        ReadAll = false;
    }

    [RelayCommand]
    private void ShowEverything()
    {
        SearchText = string.Empty;
        Topic = null;
        ReadAll = true;
    }

    [RelayCommand]
    private void Jump(HelpTopic? topic) { if (topic is not null) JumpRequested?.Invoke(topic); }

    [RelayCommand]
    private void Go(HelpHowTo? howTo)
    {
        if (howTo?.Target is { } target) NavigateRequested?.Invoke(PageFor(target));
    }

    /// <summary>The page name <see cref="MainViewModel"/> routes for a target.</summary>
    public static string PageFor(HelpTarget target) => target switch
    {
        HelpTarget.Home => "Dashboard",
        HelpTarget.Activity => "History",
        HelpTarget.CodeTemplates => "Guidelines",
        HelpTarget.Providers => "AdminProviders",
        HelpTarget.Workspaces => "AdminWorkspaces",
        HelpTarget.PlatformIntegrations => "AdminPlatformIntegrations",
        HelpTarget.Users => "Admin",
        _ => target.ToString(),
    };
}

/// <summary>A heading on the Help home and the topic cards under it.</summary>
public sealed record HelpGroupRow(string Title, IReadOnlyList<HelpTopic> Topics);
