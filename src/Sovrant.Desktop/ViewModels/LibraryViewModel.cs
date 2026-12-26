using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Api.Ui;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Desktop.ViewModels;

/// <summary>What the Library's drawer is showing.</summary>
public enum LibraryPanel
{
    Item,
    Menu,
    Upload,
    Page,
    Edit,
    Remove,
}

/// <summary>A card on the Library screen.</summary>
public sealed record LibraryCardViewModel(LibraryItem Item, string Icon, string Sub, string Who)
{
    public string Name => Item.Name;
    public string State => Item.Readable ? "Ready" : "Can't read";
    public bool Readable => Item.Readable;
    public string Use => Item.Use switch { LibraryUse.Always => "Always used", LibraryUse.Off => "Off", _ => string.Empty };
    public bool HasUse => Use.Length > 0;
}

/// <summary>A file picked for upload.</summary>
public sealed record LibraryFile(string Name, Func<Task<byte[]>> Read);

/// <summary>
/// Phase 169 - the Library screen: the documents and pages agents can read (Web's <c>Library.razor</c>). Every rule is the
/// Library service's; this only shows what it allows.
/// </summary>
public partial class LibraryViewModel : ViewModelBase
{
    private const long MaxBytes = 25 * 1024 * 1024;

    private readonly ILibraryService _library;
    private readonly IWorkspaceService _workspaces;
    private readonly IProjectService _projects;
    private readonly IUserService _users;
    private readonly ActiveContextViewModel _context;
    private LibraryPlace? _place;
    private List<LibraryCardViewModel> _all = [];
    private HashSet<string>? _textMatches;
    private string _category = "all";

    public LibraryViewModel(ILibraryService library, IWorkspaceService workspaces, IProjectService projects, IUserService users,
        ActiveContextViewModel context)
    {
        _library = library;
        _workspaces = workspaces;
        _projects = projects;
        _users = users;
        _context = context;
        Paging.Changed += (_, _) => ApplyFilter(resetPage: false);
        Audience.Picked += a => { if (Panel == LibraryPanel.Item) _ = ChangeAsync(audience: a); };
        _ = LoadAsync();
    }

    /// <summary>"Ask about it": the text a new chat should start with.</summary>
    public event Action<string>? AskRequested;

    public ObservableCollection<LibraryCardViewModel> Items { get; } = [];
    public ObservableCollection<GalleryChip> Chips { get; } = [];
    public GalleryPaging Paging { get; } = new() { Noun = "items" };
    public LibraryAudienceViewModel Audience { get; } = new();
    public ObservableCollection<LibraryFile> Files { get; } = [];
    public IReadOnlyCollection<string> Extensions => _library.Extensions;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _subtitle = "What your agents can read";

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private string _emptyText = "Give your agents something to read";

    [ObservableProperty]
    private bool _isDrawerOpen;

    [ObservableProperty]
    private bool _canAddSomething;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsItem), nameof(IsMenu), nameof(IsUpload), nameof(IsPageForm), nameof(IsNewPage),
        nameof(IsRemove), nameof(ShowsAudience), nameof(DrawerTitle), nameof(DrawerSubtitle), nameof(SubmitLabel), nameof(HasSubmit),
        nameof(ShowsItemActions), nameof(ShowsChange), nameof(ShowsEdit), nameof(ShowsReplace))]
    private LibraryPanel _panel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DrawerTitle), nameof(DrawerSubtitle), nameof(ShowsItemActions), nameof(ShowsChange),
        nameof(ShowsEdit), nameof(ShowsReplace), nameof(Note), nameof(IsUnreadable))]
    private LibraryCardViewModel? _selected;

    [ObservableProperty]
    private string _details = string.Empty;

    [ObservableProperty]
    private string _preview = string.Empty;

    [ObservableProperty]
    private string _error = string.Empty;

    [ObservableProperty]
    private string _pageName = string.Empty;

    [ObservableProperty]
    private string _pageText = string.Empty;

    [ObservableProperty]
    private string _fileList = "No files chosen.";

    [ObservableProperty]
    private bool _useRelevant;

    [ObservableProperty]
    private bool _useAlways;

    [ObservableProperty]
    private bool _useOff;

    public bool IsItem => Panel == LibraryPanel.Item;
    public bool IsMenu => Panel == LibraryPanel.Menu;
    public bool IsUpload => Panel == LibraryPanel.Upload;
    public bool IsPageForm => Panel is LibraryPanel.Page or LibraryPanel.Edit;
    public bool IsNewPage => Panel == LibraryPanel.Page;
    public bool IsRemove => Panel == LibraryPanel.Remove;
    public bool ShowsAudience => Panel is LibraryPanel.Item or LibraryPanel.Upload or LibraryPanel.Page;
    public bool HasSubmit => Panel is LibraryPanel.Upload or LibraryPanel.Page or LibraryPanel.Edit or LibraryPanel.Remove;
    public string SubmitLabel => Panel switch { LibraryPanel.Remove => "Remove", LibraryPanel.Edit => "Save", _ => "Add" };

    private bool Manages => _place is not null && Selected is not null && LibraryAccess.CanManage(_place.Viewer, Selected.Item);
    public bool ShowsItemActions => IsItem && Selected is { Readable: true };
    public bool ShowsChange => IsItem && Manages;
    public bool ShowsEdit => ShowsChange && Selected!.Item.Kind == LibraryKind.Page;
    public bool ShowsReplace => ShowsChange && Selected!.Item.Kind == LibraryKind.Document;
    public bool IsUnreadable => Selected is { Readable: false };

    public string Note => Selected is null || Manages
        ? string.Empty
        : Selected.Item.Scope == LibraryScope.Team ? "Your admins manage team knowledge" : "The project's Lead and contributors manage this";

    public string DrawerTitle => Panel switch
    {
        LibraryPanel.Menu => "Add knowledge",
        LibraryPanel.Upload => "Upload documents",
        LibraryPanel.Page => "Write a page",
        LibraryPanel.Edit => "Edit page",
        LibraryPanel.Remove => "Remove from the Library?",
        _ => Selected?.Name ?? string.Empty,
    };

    public string DrawerSubtitle => Panel switch
    {
        LibraryPanel.Menu => "Your agents read it. They never change it.",
        LibraryPanel.Upload => "Up to 25 MB each.",
        LibraryPanel.Item => Selected?.Sub ?? string.Empty,
        _ => string.Empty,
    };

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            _place = await LibraryPlace.LoadAsync(_library, _workspaces, _projects, App.SovrantUserId, _context.ActiveWorkspaceId);
            var items = _place is null ? [] : (await _library.ListAsync(_place.Viewer)).OrderByDescending(i => i.UpdatedAt).ToList();
            _all = items.Select(i => new LibraryCardViewModel(i, Icon(i), Sub(i), _place!.Who(i))).ToList();
            Subtitle = $"What your agents can read · {_place?.WorkspaceName ?? "Personal"} workspace";
            CanAddSomething = _place is not null && LibraryAccess.CanAdd(_place.Viewer, LibraryScope.Me, null);
            BuildChips();
            await SearchAsync(resetPage: false);
        }
        catch (Exception ex) when (ex is LibraryException or NotSupportedException or System.Data.Common.DbException)
        {
            EmptyText = $"The Library couldn't be loaded: {ex.Message}";
            _all = [];
            ApplyFilter(resetPage: true);
        }
    }

    private bool InChip(LibraryCardViewModel card, string chip) => chip switch
    {
        "team" => card.Item.Scope == LibraryScope.Team,
        "project" => card.Item.Scope == LibraryScope.Project
            && (string.IsNullOrEmpty(_context.ActiveProjectId) || card.Item.ProjectId == _context.ActiveProjectId),
        "me" => card.Item.Scope == LibraryScope.Me,
        _ => true,
    };

    private void BuildChips()
    {
        Chips.Clear();
        foreach (var (key, label) in new[] { ("all", "All"), ("team", "Team"), ("project", "This project"), ("me", "Just me") })
            Chips.Add(new GalleryChip(key, label, _all.Count(c => InChip(c, key))) { IsSelected = key == _category });
    }

    [RelayCommand]
    private void SelectChip(GalleryChip chip)
    {
        if (chip is null) return;
        _category = chip.Key;
        foreach (var c in Chips) c.IsSelected = c.Key == chip.Key;
        ApplyFilter(resetPage: true);
    }

    partial void OnSearchTextChanged(string value) => _ = SearchAsync(resetPage: true);

    private async Task SearchAsync(bool resetPage)
    {
        var needle = SearchText.Trim();
        HashSet<string>? matches = null;
        if (needle.Length > 0 && _place is not null)
        {
            matches = new(StringComparer.Ordinal);
            foreach (var card in _all.Where(c => c.Readable))
            {
                if ((await _library.GetTextAsync(_place.Viewer, card.Item.ItemId)).Contains(needle, StringComparison.OrdinalIgnoreCase))
                    matches.Add(card.Item.ItemId);
            }
        }
        // A slower, older search must not replace the result of what is typed now.
        if (needle != SearchText.Trim()) return;
        _textMatches = matches;
        ApplyFilter(resetPage);
    }

    private void ApplyFilter(bool resetPage)
    {
        var needle = SearchText.Trim();
        var matched = _all.Where(c => InChip(c, _category)
            && (needle.Length == 0 || c.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || _textMatches?.Contains(c.Item.ItemId) == true)).ToList();
        Paging.SetTotal(matched.Count, resetPage);
        Items.Clear();
        foreach (var c in Paging.Slice(matched)) Items.Add(c);
        IsEmpty = matched.Count == 0;
        EmptyText = _all.Count == 0 ? "Give your agents something to read" : "Nothing matches";
    }

    [RelayCommand]
    private async Task SelectItemAsync(LibraryCardViewModel card)
    {
        if (card is null || _place is null) return;
        Selected = card;
        Preview = string.Empty;
        Error = string.Empty;
        Panel = LibraryPanel.Item;
        var item = card.Item;
        Audience.Show(_place, new LibraryAudience(item.Scope, item.ProjectId), _context.ActiveProjectId, Manages);
        (UseRelevant, UseAlways, UseOff) = (item.Use == LibraryUse.Relevant, item.Use == LibraryUse.Always, item.Use == LibraryUse.Off);
        var addedBy = item.OwnerUserId == App.SovrantUserId
            ? "You"
            : (await _users.GetAsync(item.OwnerUserId))?.Email ?? "Someone who has left";
        Details = $"Added by {addedBy} on {item.AddedAt.LocalDateTime:MMM d, yyyy}. Updated {item.UpdatedAt.LocalDateTime:MMM d, yyyy h:mm tt}.";
        IsDrawerOpen = true;
    }

    [RelayCommand]
    private void CloseDrawer()
    {
        IsDrawerOpen = false;
        Selected = null;
        Error = string.Empty;
    }

    [RelayCommand]
    private void BeginAdd()
    {
        Selected = null;
        Error = string.Empty;
        Panel = LibraryPanel.Menu;
        IsDrawerOpen = true;
    }

    [RelayCommand]
    private void BeginUpload() => BeginForm(LibraryPanel.Upload);

    [RelayCommand]
    private void BeginPage() => BeginForm(LibraryPanel.Page);

    private void BeginForm(LibraryPanel panel)
    {
        if (_place is null) return;
        Error = string.Empty;
        PageName = PageText = string.Empty;
        SetFiles([]);
        Audience.Show(_place, LibraryAudience.JustMe, _context.ActiveProjectId);
        Panel = panel;
    }

    public void SetFiles(IReadOnlyList<LibraryFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        Error = files.Count > 20 ? "Choose up to 20 files at a time." : string.Empty;
        Files.Clear();
        foreach (var f in files.Take(20)) Files.Add(f);
        FileList = Files.Count == 0 ? "No files chosen." : string.Join(", ", Files.Select(f => f.Name));
    }

    [RelayCommand]
    private async Task EditAsync()
    {
        if (_place is null || Selected is null) return;
        Error = string.Empty;
        PageName = Selected.Name;
        PageText = await _library.GetTextAsync(_place.Viewer, Selected.Item.ItemId);
        Panel = LibraryPanel.Edit;
    }

    [RelayCommand]
    private void BeginRemove()
    {
        Error = string.Empty;
        Panel = LibraryPanel.Remove;
    }

    [RelayCommand]
    private async Task TogglePreviewAsync()
    {
        if (Preview.Length > 0 || _place is null || Selected is null)
        {
            Preview = string.Empty;
            return;
        }
        var text = await _library.GetTextAsync(_place.Viewer, Selected.Item.ItemId);
        Preview = text.Length > 20_000 ? text[..20_000] + "\n\n... (the rest is not shown)" : text;
    }

    [RelayCommand]
    private void Ask()
    {
        if (Selected is not null)
            AskRequested?.Invoke($"Using “{Selected.Name}” from the Library, ");
    }

    [RelayCommand]
    private async Task SetUseAsync(string use) => await ChangeAsync(use: Enum.Parse<LibraryUse>(use));

    private async Task ChangeAsync(LibraryAudience? audience = null, LibraryUse? use = null)
    {
        if (_place is null || Selected is null) return;
        var id = Selected.Item.ItemId;
        var refused = string.Empty;
        try
        {
            await _library.UpdateAsync(_place.Viewer, id, audience: audience, use: use);
        }
        catch (LibraryException ex)
        {
            refused = ex.Message;
        }
        await ReopenAsync(id);
        Error = refused;
    }

    /// <summary>Loads again and shows the item as it is stored now.</summary>
    private async Task ReopenAsync(string itemId)
    {
        await LoadAsync();
        if (_all.FirstOrDefault(c => c.Item.ItemId == itemId) is { } card)
            await SelectItemAsync(card);
        else
            CloseDrawer();
    }

    /// <summary>Replaces the selected document with a picked file.</summary>
    public async Task ReplaceAsync(LibraryFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (_place is null || Selected is null) return;
        var id = Selected.Item.ItemId;
        try
        {
            await _library.ReplaceAsync(_place.Viewer, id, file.Name, await file.Read());
            await ReopenAsync(id);
        }
        catch (Exception ex) when (ex is LibraryException or IOException or UnauthorizedAccessException)
        {
            Error = ex.Message;
        }
    }

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (_place is null) return;
        Error = string.Empty;
        try
        {
            switch (Panel)
            {
                case LibraryPanel.Upload:
                    await UploadAsync();
                    return;
                case LibraryPanel.Page:
                    await _library.AddPageAsync(_place.Viewer, Audience.Value, PageName, PageText);
                    break;
                case LibraryPanel.Edit:
                    var id = Selected!.Item.ItemId;
                    await _library.UpdateAsync(_place.Viewer, id, name: PageName, text: PageText);
                    await ReopenAsync(id);
                    return;
                case LibraryPanel.Remove:
                    await _library.RemoveAsync(_place.Viewer, Selected!.Item.ItemId);
                    break;
                default:
                    return;
            }
            CloseDrawer();
            await LoadAsync();
        }
        catch (LibraryException ex)
        {
            Error = ex.Message;
        }
    }

    // One file that can't be taken doesn't stop the rest; what is left in the panel is what failed.
    private async Task UploadAsync()
    {
        if (Files.Count == 0)
        {
            Error = "Choose a file first.";
            return;
        }
        var failed = new List<LibraryFile>();
        var reasons = new List<string>();
        foreach (var file in Files.ToList())
        {
            try
            {
                await _library.AddDocumentAsync(_place!.Viewer, Audience.Value, file.Name, await file.Read());
            }
            catch (Exception ex) when (ex is LibraryException or IOException or UnauthorizedAccessException)
            {
                failed.Add(file);
                reasons.Add($"{file.Name}: {ex.Message}");
            }
        }
        await LoadAsync();
        if (failed.Count == 0)
        {
            CloseDrawer();
            return;
        }
        SetFiles(failed);
        Error = string.Join(' ', reasons);
    }

    /// <summary>Reads a picked file, refusing one over the limit before it is read into memory.</summary>
    public static async Task<byte[]> ReadFileAsync(string name, Func<Task<Stream>> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        await using var stream = await open();
        if (stream.CanSeek && stream.Length > MaxBytes)
            throw new LibraryException($"{name} is larger than 25 MB.");
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    private static string Icon(LibraryItem item) => item.Kind == LibraryKind.Page
        ? IconNames.Rename
        : Path.GetExtension(item.FileName ?? string.Empty).ToUpperInvariant() switch
        {
            ".PDF" => IconNames.FilePdf,
            ".DOCX" => IconNames.FileWord,
            ".XLSX" or ".CSV" => IconNames.FileSheet,
            ".PPTX" => IconNames.FileSlides,
            ".MD" or ".MARKDOWN" => IconNames.FileMarkdown,
            _ => IconNames.File,
        };

    private static string Sub(LibraryItem item)
    {
        if (item.Kind == LibraryKind.Page)
            return "Written here";
        var type = Path.GetExtension(item.FileName ?? string.Empty).TrimStart('.').ToUpperInvariant();
        return item.PageCount is { } pages ? $"{type} · {pages} {(pages == 1 ? "page" : "pages")}" : type;
    }
}
