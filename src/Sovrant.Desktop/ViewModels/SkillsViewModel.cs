using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Skills;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Desktop.ViewModels;

/// <summary>What the Skills drawer is showing.</summary>
public enum SkillPanel
{
    Item,
    Menu,
    Write,
    Edit,
    Paste,
    Upload,
    Refused,
    Git,
    Found,
    Update,
    Remove,
}

/// <summary>A card on the Skills screen.</summary>
public sealed record SkillCardViewModel(TeamSkill Skill, string Who, string Source)
{
    public string Name => Skill.Title;
    public string Command => Skill.Command;
    public string Description => Skill.Description;
    public bool HasUpdate => Skill.UpdateCommit is not null;
    public bool HasScripts => Skill.HasScripts;
    public string ScriptState => Skill.ScriptsAllowed ? "Script allowed" : "Script off";
}

/// <summary>A skill found in a repository, with its tick.</summary>
public sealed partial class FoundSkillViewModel(FoundSkill found) : ViewModelBase
{
    public FoundSkill Found { get; } = found;
    public string Name => Found.Package?.Markdown.Name ?? (Found.Path.Length == 0 ? "This folder" : Found.Path);
    public string Description => Found.Package?.Markdown.Description ?? string.Empty;
    public bool CanAdd => Found.Package is not null;
    public string Warnings => Found.Package is { } p ? string.Join("\n", p.Warnings) : $"Can't be added. {Found.Refused}";
    public string Files => Found.Package is { } p ? string.Join(", ", p.Files.Select(f => f.Path)) : string.Empty;
    public string Contents => Found.Package is { } p
        ? string.Join("\n\n", p.Files.Select(f => $"=== {f.Path} ===\n{SkillsViewModel.PreviewText(f)}"))
        : string.Empty;

    [ObservableProperty]
    private bool _isChosen;

    [ObservableProperty]
    private bool _isReading;

    [RelayCommand]
    private void Read() => IsReading = !IsReading;
}

/// <summary>
/// Phase 169 - the Skills screen: the team's own skills (Web's <c>Skills.razor</c>). Every rule is the skill service's;
/// this only shows what it allows.
/// </summary>
public partial class SkillsViewModel : ViewModelBase
{
    private readonly ISkillService _skills;
    private readonly ILibraryService _library;
    private readonly IWorkspaceService _workspaces;
    private readonly IProjectService _projects;
    private readonly IUserService _users;
    private readonly ActiveContextViewModel _context;
    private readonly Action<string>? _useInChat;
    private LibraryPlace? _place;
    private List<SkillCardViewModel> _all = [];
    private IReadOnlyList<SkillFile> _files = [];
    private string _category = "all";
    private SkillPackage? _package;
    private GitFind? _find;
    private SkillUpdate? _update;
    private bool _busy;

    public SkillsViewModel(ISkillService skills, ILibraryService library, IWorkspaceService workspaces, IProjectService projects,
        IUserService users, ActiveContextViewModel context, Action<string>? useInChat = null)
    {
        _skills = skills;
        _library = library;
        _workspaces = workspaces;
        _projects = projects;
        _users = users;
        _context = context;
        _useInChat = useInChat;
        Paging.Changed += (_, _) => ApplyFilter(resetPage: false);
        Audience.Picked += a => { if (Panel == SkillPanel.Item) _ = ChangeAsync(id => _skills.SetAudienceAsync(_place!.Viewer, id, a)); };
        _ = LoadAsync();
    }

    public ObservableCollection<SkillCardViewModel> Items { get; } = [];
    public ObservableCollection<GalleryChip> Chips { get; } = [];
    public GalleryPaging Paging { get; } = new() { Noun = "skills" };
    public LibraryAudienceViewModel Audience { get; } = new();
    public ObservableCollection<FoundSkillViewModel> Found { get; } = [];
    public ObservableCollection<string> FileNames { get; } = [];

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private string _subtitle = "How your agents do things your way";

    [ObservableProperty]
    private bool _isEmpty;

    [ObservableProperty]
    private string _emptyText = string.Empty;

    [ObservableProperty]
    private bool _isDrawerOpen;

    [ObservableProperty]
    private bool _canAddSomething;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsItem), nameof(IsMenu), nameof(IsForm), nameof(IsPaste), nameof(IsUpload), nameof(IsRefused),
        nameof(IsGit), nameof(IsFound), nameof(IsUpdate), nameof(IsRemove), nameof(ShowsAudience), nameof(DrawerTitle),
        nameof(DrawerSubtitle), nameof(SubmitLabel), nameof(HasSubmit), nameof(ShowsCopy), nameof(ShowsEdit), nameof(ShowsManage),
        nameof(ShowsGitForm), nameof(ShowsGitSetting))]
    private SkillPanel _panel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DrawerTitle), nameof(DrawerSubtitle), nameof(ShowsCopy), nameof(ShowsEdit), nameof(ShowsManage),
        nameof(Note), nameof(HasScripts), nameof(ScriptNote), nameof(ShowsAllow), nameof(ShowsTurnOff), nameof(HasUpdate))]
    private SkillCardViewModel? _selected;

    [ObservableProperty]
    private string _details = string.Empty;

    [ObservableProperty]
    private string _preview = string.Empty;

    [ObservableProperty]
    private string _error = string.Empty;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private string _command = string.Empty;

    [ObservableProperty]
    private string _instructions = string.Empty;

    [ObservableProperty]
    private string _pasted = string.Empty;

    [ObservableProperty]
    private string _checkedNote = string.Empty;

    [ObservableProperty]
    private string _warnings = string.Empty;

    [ObservableProperty]
    private string _address = string.Empty;

    [ObservableProperty]
    private string _diff = string.Empty;

    [ObservableProperty]
    private bool _gitAdminsOnly;

    [ObservableProperty]
    private bool _useAdded;

    [ObservableProperty]
    private bool _useFits;

    [ObservableProperty]
    private string _allowedBy = string.Empty;

    public bool IsItem => Panel == SkillPanel.Item;
    public bool IsMenu => Panel == SkillPanel.Menu;
    public bool IsForm => Panel is SkillPanel.Write or SkillPanel.Edit;
    public bool IsPaste => Panel == SkillPanel.Paste;
    public bool IsUpload => Panel == SkillPanel.Upload;
    public bool IsRefused => Panel == SkillPanel.Refused;
    public bool IsGit => Panel == SkillPanel.Git;
    public bool IsFound => Panel == SkillPanel.Found;
    public bool IsUpdate => Panel == SkillPanel.Update;
    public bool IsRemove => Panel == SkillPanel.Remove;
    public bool ShowsAudience => Panel is SkillPanel.Item or SkillPanel.Write or SkillPanel.Paste or SkillPanel.Upload or SkillPanel.Found;
    public bool HasSubmit => Panel is not (SkillPanel.Item or SkillPanel.Menu or SkillPanel.Refused) && (Panel != SkillPanel.Git || ShowsGitForm);
    public bool IsAdmin => _place is not null && _skills.CanAllowScripts(_place.Viewer);
    public bool ShowsGitForm => IsAdmin || !GitAdminsOnly;
    public bool ShowsGitSetting => IsGit && IsAdmin;

    private bool Manages => _place is not null && Selected is not null && _skills.CanManage(_place.Viewer, Selected.Skill);
    public bool ShowsManage => IsItem && Manages;
    public bool ShowsCopy => ShowsManage && Selected!.Skill.Origin.Kind == SkillSourceKind.Git;
    public bool ShowsEdit => ShowsManage && Selected!.Skill.Origin.Kind != SkillSourceKind.Git;
    public bool HasUpdate => Selected?.Skill.UpdateCommit is not null && Manages;
    public bool HasScripts => Selected?.Skill.HasScripts == true;
    public bool ShowsAllow => Selected?.Skill.Waiting == true && IsAdmin;
    public bool ShowsTurnOff => Selected?.Skill is { HasScripts: true, ScriptsAllowed: true } && IsAdmin;

    public string ScriptNote => Selected?.Skill switch
    {
        null => string.Empty,
        { ScriptsAllowed: true } => $"Allowed by {AllowedBy}. Each run still asks first.",
        var s when IsAdmin => $"Off. {string.Join(", ", s.Scripts)} won't run until you allow it.",
        var s => $"Off. {string.Join(", ", s.Scripts)} can't run until an admin allows it. Your admins can see that it's waiting.",
    };

    public string Note => Selected is null || Manages
        ? string.Empty
        : Selected.Skill.Scope switch
        {
            LibraryScope.Team => "Your admins manage team skills",
            LibraryScope.Project => "The project's Lead and contributors manage this",
            _ => "Its owner manages this",
        };

    public string DrawerTitle => Panel switch
    {
        SkillPanel.Menu => "Add a skill",
        SkillPanel.Write => "Write a skill",
        SkillPanel.Edit => "Edit skill",
        SkillPanel.Paste => "Paste a skill",
        SkillPanel.Upload => "Upload a skill",
        SkillPanel.Refused => "This skill can't be added",
        SkillPanel.Git => "Import from Git",
        SkillPanel.Found => Found.Count == 1 ? "1 skill found" : $"{Found.Count} skills found",
        SkillPanel.Update => $"Update {Selected?.Name}",
        SkillPanel.Remove => "Remove this skill?",
        _ => Selected?.Name ?? string.Empty,
    };

    public string DrawerSubtitle => Panel switch
    {
        SkillPanel.Menu => "Uses the open SKILL.md format, so skills from other tools work here.",
        SkillPanel.Paste => "Paste the whole SKILL.md. The name and description are read from it.",
        SkillPanel.Upload => "Choose a .zip, or a folder. It must hold a SKILL.md.",
        SkillPanel.Refused => "Nothing from it was saved.",
        SkillPanel.Git => ShowsGitForm ? "A public repository, a folder in one, or a single SKILL.md." : "Your admin allows only admins to import from Git here.",
        SkillPanel.Found => $"{ShortUrl(_find?.Url)} · {Short(_find?.Commit)}",
        SkillPanel.Update => $"{Short(_update?.FromCommit)} → {Short(_update?.ToCommit)}. Nothing changes until you choose Update.",
        SkillPanel.Item => Selected?.Command ?? string.Empty,
        _ => string.Empty,
    };

    public string SubmitLabel => Panel switch
    {
        SkillPanel.Git => "Find skills",
        SkillPanel.Found => "Add chosen",
        SkillPanel.Edit => "Save",
        SkillPanel.Update => "Update",
        SkillPanel.Remove => "Remove",
        _ => "Add skill",
    };

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            _place = await LibraryPlace.LoadAsync(_library, _workspaces, _projects, App.SovrantUserId, _context.ActiveWorkspaceId);
            var skills = _place is null ? [] : await _skills.ListAsync(_place.Viewer);
            GitAdminsOnly = _place is not null && await _skills.GitAdminsOnlyAsync(_place.Viewer.WorkspaceId);
            _all = skills.Select(s => new SkillCardViewModel(s, Who(s), Source(s))).ToList();
            Subtitle = $"How your agents do things your way · {_place?.WorkspaceName ?? "Personal"} workspace";
            CanAddSomething = _place is not null && LibraryAccess.CanAdd(_place.Viewer, LibraryScope.Me, null);
            BuildChips();
            ApplyFilter(resetPage: false);
        }
        catch (Exception ex) when (ex is SkillException or NotSupportedException or System.Data.Common.DbException)
        {
            EmptyText = $"Skills couldn't be loaded: {ex.Message}";
            _all = [];
            ApplyFilter(resetPage: true);
            EmptyText = $"Skills couldn't be loaded: {ex.Message}";
        }
    }

    private string Who(TeamSkill s) => s.Scope switch
    {
        LibraryScope.Team => "Team",
        LibraryScope.Project => _place!.ProjectName(s.ProjectId),
        _ => s.OwnerUserId == App.SovrantUserId ? "Just me" : "Someone's own",
    };

    private static string ShortUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath.Trim('/') : string.Empty;

    private static string Short(string? commit) => commit is { Length: > 7 } ? commit[..7] : commit ?? string.Empty;

    private static string Source(TeamSkill s) => s.Origin.Kind switch
    {
        SkillSourceKind.Git => $"Git · {ShortUrl(s.Origin.Url)}",
        SkillSourceKind.Upload => "Uploaded",
        SkillSourceKind.Pasted => "Pasted",
        _ => "Written here",
    };

    internal static string PreviewText(SkillFile file)
    {
        if (Array.IndexOf(file.Content, (byte)0) >= 0 || file.Content.AsSpan().StartsWith("%PDF"u8))
            return "A picture or PDF, not shown here.";
        var text = Encoding.UTF8.GetString(file.Content);
        return text.Length > 20_000 ? text[..20_000] + "\n\n... (the rest is not shown)" : text;
    }

    private bool InChip(SkillCardViewModel card, string chip) => chip switch
    {
        "team" => card.Skill.Scope == LibraryScope.Team,
        "project" => card.Skill.Scope == LibraryScope.Project
            && (string.IsNullOrEmpty(_context.ActiveProjectId) || card.Skill.ProjectId == _context.ActiveProjectId),
        "me" => card.Skill.Scope == LibraryScope.Me && card.Skill.OwnerUserId == App.SovrantUserId,
        "waiting" => card.Skill.Waiting,
        _ => true,
    };

    private void BuildChips()
    {
        Chips.Clear();
        List<(string, string)> chips = [("all", "All"), ("team", "Team"), ("project", "This project"), ("me", "Just me")];
        if (IsAdmin)
            chips.Add(("waiting", "Waiting for approval"));
        foreach (var (key, label) in chips)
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

    partial void OnSearchTextChanged(string value) => ApplyFilter(resetPage: true);

    private void ApplyFilter(bool resetPage)
    {
        var needle = SearchText.Trim();
        var matched = _all.Where(c => InChip(c, _category)
            && $"{c.Skill.Name} {c.Name} {c.Description} {c.Command}".Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();
        Paging.SetTotal(matched.Count, resetPage);
        Items.Clear();
        foreach (var c in Paging.Slice(matched)) Items.Add(c);
        IsEmpty = matched.Count == 0;
        EmptyText = _all.Count == 0
            ? "Teach your agents how you work. Write a skill, paste one, or import from Git. The ones Sovrant ships are in Help."
            : "Nothing matches";
    }

    [RelayCommand]
    private async Task SelectSkillAsync(SkillCardViewModel card)
    {
        if (card is null || _place is null) return;
        Show(card);
        try
        {
            _files = await _skills.FilesAsync(_place.Viewer, card.Skill.SkillId);
            FileNames.Clear();
            foreach (var file in _files) FileNames.Add(file.Path);
            var addedBy = await NameAsync(card.Skill.OwnerUserId);
            AllowedBy = card.Skill.ScriptsAllowedBy is { } by ? await NameAsync(by) : string.Empty;
            OnPropertyChanged(nameof(ScriptNote));
            var source = card.Skill.Origin.Kind == SkillSourceKind.Git ? $"{card.Source} at {Short(card.Skill.Origin.Commit)}" : card.Source;
            Details = $"Added by {addedBy}. Source: {source}. Updated {card.Skill.UpdatedAt.LocalDateTime:MMM d, yyyy h:mm tt}.";
        }
        catch (SkillException ex)
        {
            Error = ex.Message;
            return;
        }

        // Looking for a newer version changes nothing but the badge.
        if (card.Skill.Origin.Kind == SkillSourceKind.Git && card.Skill.UpdateCommit is null && Manages)
        {
            try
            {
                if (await _skills.CheckUpdateAsync(_place.Viewer, card.Skill.SkillId) is not null)
                    await LoadAsync();
                if (Selected?.Skill.SkillId == card.Skill.SkillId && _all.FirstOrDefault(c => c.Skill.SkillId == card.Skill.SkillId) is { } now)
                    Selected = now;
            }
            catch (SkillException)
            {
                // The repository can't be read now; the skill keeps working as it is.
            }
        }
    }

    private void Show(SkillCardViewModel card)
    {
        Selected = card;
        Preview = Error = CheckedNote = Warnings = string.Empty;
        Panel = SkillPanel.Item;
        var skill = card.Skill;
        Audience.Show(_place!, new LibraryAudience(skill.Scope, skill.ProjectId), _context.ActiveProjectId, Manages);
        (UseAdded, UseFits) = (skill.Use == SkillUse.Added, skill.Use == SkillUse.Fits);
        IsDrawerOpen = true;
    }

    private async Task<string> NameAsync(string userId) =>
        userId == App.SovrantUserId ? "You" : (await _users.GetAsync(userId))?.Email ?? "Someone who has left";

    [RelayCommand]
    private void ReadFile(string path)
    {
        if (_files.FirstOrDefault(f => f.Path == path) is { } file)
            Preview = PreviewText(file);
    }

    [RelayCommand]
    private void ReadScript()
    {
        if (_files.FirstOrDefault(f => f.IsScript) is { } file)
            Preview = PreviewText(file);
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
        Error = CheckedNote = Warnings = string.Empty;
        Panel = SkillPanel.Menu;
        IsDrawerOpen = true;
    }

    [RelayCommand]
    private void Begin(string panel) => BeginForm(Enum.Parse<SkillPanel>(panel));

    private void BeginForm(SkillPanel panel)
    {
        if (_place is null) return;
        Error = CheckedNote = Warnings = string.Empty;
        Name = Description = Command = Instructions = Pasted = string.Empty;
        _package = null;
        Audience.Show(_place, LibraryAudience.JustMe, _context.ActiveProjectId);
        Panel = panel;
    }

    partial void OnPastedChanged(string value)
    {
        if (Panel != SkillPanel.Paste) return;
        _package = null;
        Error = CheckedNote = Warnings = string.Empty;
        if (value.Trim().Length == 0) return;
        Take(() => SkillFileChecks.Check([("SKILL.md", Encoding.UTF8.GetBytes(value))]), refuse: false);
    }

    private void Take(Func<SkillPackage> check, bool refuse)
    {
        try
        {
            var package = check();
            _package = package;
            var scripts = package.Scripts.Count();
            CheckedNote = $"{package.Markdown.Name} · command {package.Markdown.Command ?? "/" + package.Markdown.Name} · "
                + (package.Files.Count == 1 ? "1 file" : $"{package.Files.Count} files")
                + scripts switch { 0 => string.Empty, 1 => " · 1 script", _ => $" · {scripts} scripts" }
                + ". File checks passed. This is not a virus guarantee.";
            Warnings = string.Join("\n", package.Warnings);
            Error = string.Empty;
        }
        catch (Exception ex) when (ex is SkillException or IOException or UnauthorizedAccessException)
        {
            _package = null;
            CheckedNote = Warnings = string.Empty;
            Error = ex.Message;
            if (refuse) Panel = SkillPanel.Refused;
        }
    }

    /// <summary>A picked .zip.</summary>
    public void SetZip(byte[] zip) => Take(() => SkillFileChecks.Check(SkillFileChecks.Unzip(zip)), refuse: true);

    /// <summary>A picked folder, read with the same limits as a zip.</summary>
    public void SetFolder(string folder) => Take(() => SkillFileChecks.Check(ReadFolder(folder)), refuse: true);

    private static List<(string, byte[])> ReadFolder(string folder)
    {
        var files = new List<(string, byte[])>();
        long total = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 };
        foreach (var path in Directory.EnumerateFileSystemEntries(folder, "*", options))
        {
            var info = new FileInfo(path);
            var relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
            if (info.LinkTarget is not null)
                throw new SkillException($"{relative} is a link. Skills can't hold links.");
            if (Directory.Exists(path))
                continue;
            if (files.Count >= SkillFileChecks.MaxFiles)
                throw new SkillException($"A skill can hold up to {SkillFileChecks.MaxFiles} files.");
            total += info.Length;
            if (total > SkillFileChecks.MaxTotalBytes)
                throw new SkillException($"A skill can be up to {SkillFileChecks.MaxTotalBytes / 1024 / 1024} MB.");
            files.Add((relative, File.ReadAllBytes(path)));
        }
        return files;
    }

    /// <summary>Why a picked zip can't be read, such as being too large.</summary>
    public void Refuse(string why)
    {
        Error = why;
        Panel = SkillPanel.Refused;
    }

    [RelayCommand]
    private void Edit()
    {
        if (Selected is null) return;
        var skill = Selected.Skill;
        Error = CheckedNote = Warnings = string.Empty;
        (Name, Description, Command, Instructions) = (skill.Name, skill.Description, skill.Command, skill.Instructions);
        Panel = SkillPanel.Edit;
    }

    [RelayCommand]
    private void BeginRemove()
    {
        Error = CheckedNote = Warnings = string.Empty;
        Panel = SkillPanel.Remove;
    }

    [RelayCommand]
    private Task CopyAsync() => ChangeAsync(id => _skills.CopyAsync(_place!.Viewer, id, App.SovrantUserId));

    [RelayCommand]
    private Task SetUseAsync(string use) => ChangeAsync(id => _skills.SetUseAsync(_place!.Viewer, id, Enum.Parse<SkillUse>(use)));

    [RelayCommand]
    private Task AllowAsync() => ChangeAsync(id => _skills.SetScriptsAllowedAsync(_place!.Viewer, id, true, App.SovrantUserId));

    [RelayCommand]
    private Task TurnOffAsync() => ChangeAsync(id => _skills.SetScriptsAllowedAsync(_place!.Viewer, id, false, App.SovrantUserId));

    [RelayCommand]
    private async Task SetGitSettingAsync()
    {
        if (_place is null) return;
        try
        {
            await _skills.SetGitAdminsOnlyAsync(_place.Viewer, GitAdminsOnly);
        }
        catch (SkillException ex)
        {
            Error = ex.Message;
        }
    }

    [RelayCommand]
    private void UseInChat()
    {
        if (Selected is not null)
            _useInChat?.Invoke(Selected.Skill.SkillId);
    }

    /// <summary>The selected skill's zip, for the view to save.</summary>
    public async Task<(string FileName, byte[] Zip)?> ExportAsync() =>
        _place is null || Selected is null ? null
            : (Selected.Skill.Name + ".zip", await _skills.ExportAsync(_place.Viewer, Selected.Skill.SkillId));

    private async Task ChangeAsync(Func<string, Task<TeamSkill>> change)
    {
        if (_place is null || Selected is null) return;
        var id = Selected.Skill.SkillId;
        var refused = string.Empty;
        try
        {
            id = (await change(id)).SkillId;
        }
        catch (SkillException ex)
        {
            refused = ex.Message;
        }
        await ReopenAsync(id);
        Error = refused;
    }

    private async Task ReopenAsync(string skillId)
    {
        await LoadAsync();
        if (_all.FirstOrDefault(c => c.Skill.SkillId == skillId) is { } card)
            await SelectSkillAsync(card);
        else
            CloseDrawer();
    }

    [RelayCommand]
    private async Task ReviewUpdateAsync()
    {
        if (_place is null || Selected is null) return;
        Error = string.Empty;
        try
        {
            _update = await _skills.CheckUpdateAsync(_place.Viewer, Selected.Skill.SkillId);
            if (_update is null)
            {
                await ReopenAsync(Selected.Skill.SkillId);
                return;
            }
            Diff = string.Join("\n", _update.Diff);
            Warnings = string.Join("\n", _update.Warnings);
            CheckedNote = (_update.ChangedFiles.Count == 1 ? "1 file changed. " : $"{_update.ChangedFiles.Count} files changed. ")
                + (Selected.Skill.HasScripts || _update.ChangedScripts.Count > 0
                    ? "Its files changed, so its scripts are off until an admin allows them again."
                    : "No scripts.");
            Panel = SkillPanel.Update;
        }
        catch (SkillException ex)
        {
            Error = ex.Message;
        }
    }

    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (_place is null || _busy) return;
        _busy = true;
        Error = string.Empty;
        var viewer = _place.Viewer;
        var me = App.SovrantUserId;
        try
        {
            switch (Panel)
            {
                case SkillPanel.Write:
                    var written = SkillMarkdown.Checked(Name, Description, Command, Instructions);
                    var file = new SkillFile("SKILL.md", Encoding.UTF8.GetBytes(written.ToText()), false);
                    await _skills.AddAsync(viewer, Audience.Value, new SkillPackage(written, [file], []), SkillSourceKind.Written, me);
                    break;
                case SkillPanel.Paste:
                case SkillPanel.Upload:
                    if (_package is null)
                    {
                        Error = Panel == SkillPanel.Paste ? "Paste a SKILL.md first." : "Choose a zip or a folder first.";
                        return;
                    }
                    await _skills.AddAsync(viewer, Audience.Value, _package,
                        Panel == SkillPanel.Paste ? SkillSourceKind.Pasted : SkillSourceKind.Upload, me);
                    break;
                case SkillPanel.Edit:
                    var id = Selected!.Skill.SkillId;
                    await _skills.EditAsync(viewer, id, SkillMarkdown.Checked(Name, Description, Command, Instructions));
                    await ReopenAsync(id);
                    return;
                case SkillPanel.Git:
                    var find = await _skills.FindAsync(viewer, Address);
                    _find = find;
                    Found.Clear();
                    // Nothing that says to download and run something is ticked for the person.
                    foreach (var found in find.Skills)
                    {
                        Found.Add(new FoundSkillViewModel(found)
                        {
                            IsChosen = found.Package is { } p && !p.Warnings.Any(w => w.Contains("download", StringComparison.OrdinalIgnoreCase)),
                        });
                    }
                    Panel = SkillPanel.Found;
                    return;
                case SkillPanel.Found:
                    await _skills.ImportAsync(viewer, Audience.Value, _find!, Found.Where(f => f.IsChosen).Select(f => f.Found.Path).ToList(), me);
                    break;
                case SkillPanel.Update:
                    var updating = Selected!.Skill.SkillId;
                    await _skills.ApplyUpdateAsync(viewer, updating, _update!.ToCommit);
                    await ReopenAsync(updating);
                    return;
                case SkillPanel.Remove:
                    await _skills.RemoveAsync(viewer, Selected!.Skill.SkillId);
                    break;
                default:
                    return;
            }
            CloseDrawer();
            await LoadAsync();
        }
        catch (SkillException ex)
        {
            Error = ex.Message;
        }
        finally
        {
            _busy = false;
        }
    }
}
