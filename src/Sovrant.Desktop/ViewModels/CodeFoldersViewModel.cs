using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Users;

namespace Sovrant.Desktop.ViewModels;

/// <summary>One code folder somebody works in.</summary>
public sealed record GrantedFolder(CodeFolderRow Row, string Path, bool IsNewFiles)
{
    public string NewFilesLabel => IsNewFiles ? "Stop new files" : "New files here";
}

/// <summary>A project, everyone, or a person, and the code folders they work in.</summary>
public partial class CodeFolderRow(string key, string name, string kind) : ViewModelBase
{
    public string Key => key;
    public string Name => name;
    public string Kind => kind;
    public ObservableCollection<GrantedFolder> Folders { get; } = [];
    public bool HasNoFolders => Folders.Count == 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangeLabel))]
    private bool _isOpen;

    public string ChangeLabel => IsOpen ? "Done" : "Change";

    [ObservableProperty]
    private string _newFolder = string.Empty;

    internal void Show(CodeFolderGrant grant)
    {
        Folders.Clear();
        foreach (var folder in grant.Folders)
            Folders.Add(new(this, folder, folder == grant.NewFiles));
        OnPropertyChanged(nameof(HasNoFolders));
    }
}

/// <summary>
/// Governance → Code folders while connected to a Server (Phase 146 step 3): the server's code folders and who
/// works in them. Each change is saved as it is made.
/// </summary>
public partial class CodeFoldersViewModel(ICodeFolderAdmin admin, IUserService? users = null) : ViewModelBase
{
    private const string EveryoneKey = "everyone";
    private const string ProjectPrefix = "project:";
    private const string PersonPrefix = "person:";

    private CodeFolderUse _use = new();
    private IReadOnlyList<User> _people = [];

    public ObservableCollection<CodeFolderLocation> Folders { get; } = [];
    public ObservableCollection<CodeFolderRow> Rows { get; } = [];

    /// <summary>People without folders of their own, who can be given some.</summary>
    public ObservableCollection<User> Others { get; } = [];

    public bool HasFolders => Folders.Count > 0;
    public bool HasNoFolders => Folders.Count == 0;

    [ObservableProperty]
    private string _newLocation = string.Empty;

    [ObservableProperty]
    private string _problem = string.Empty;

    [ObservableProperty]
    private User? _personToAdd;

    /// <summary>Raised when the code folders change, which changes what a path resolves to.</summary>
    public event EventHandler? Changed;

    public async Task LoadAsync()
    {
        try
        {
            if (users is not null)
                _people = await users.ListAsync();
            await ReadAsync(open: null);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            Problem = $"Couldn't read the code folders: {ex.Message}";
        }
    }

    private async Task ReadAsync(string? open, User? adding = null)
    {
        var settings = await admin.GetAsync();
        _use = settings.Use;

        Folders.Clear();
        foreach (var folder in settings.Folders)
            Folders.Add(folder);
        OnPropertyChanged(nameof(HasFolders));
        OnPropertyChanged(nameof(HasNoFolders));

        Rows.Clear();
        foreach (var project in settings.Projects)
            AddRow(ProjectPrefix + project.ProjectId, project.Name, "Project", _use.For(project.ProjectId, null), open);
        AddRow(EveryoneKey, "Chats outside a project", "Everyone", _use.Everyone ?? new([]), open);
        Others.Clear();
        foreach (var user in _people)
        {
            var has = _use.People.TryGetValue(user.UserId, out var grant);
            if (has || user.UserId == adding?.UserId)
                AddRow(PersonPrefix + user.UserId, user.Email ?? user.UserId, "Person · outside a project", grant ?? new([]), open);
            else
                Others.Add(user);
        }
    }

    private void AddRow(string key, string name, string kind, CodeFolderGrant grant, string? open)
    {
        var row = new CodeFolderRow(key, name, kind) { IsOpen = key == open };
        row.Show(grant);
        Rows.Add(row);
    }

    partial void OnPersonToAddChanged(User? value)
    {
        if (value is not null)
            _ = ReadAsync(PersonPrefix + value.UserId, value);
    }

    [RelayCommand]
    private void Toggle(CodeFolderRow row)
    {
        var open = !row.IsOpen;
        foreach (var other in Rows)
            other.IsOpen = false;
        row.IsOpen = open;
        Problem = string.Empty;
    }

    [RelayCommand]
    private async Task AddLocationAsync()
    {
        var path = NewLocation.Trim();
        if (path.Length == 0 || Folders.Any(f => f.Path == path)) return;
        if (await SaveAsync([.. Folders.Select(f => f.Path), path], null))
            NewLocation = string.Empty;
    }

    [RelayCommand]
    private async Task RemoveLocationAsync(CodeFolderLocation folder) =>
        await SaveAsync([.. Folders.Where(f => f != folder).Select(f => f.Path)], null);

    [RelayCommand]
    private Task AddFolderAsync(CodeFolderRow row)
    {
        var folder = row.NewFolder.Trim();
        if (folder.Length == 0 || row.Folders.Any(f => f.Path == folder)) return Task.CompletedTask;
        if (!CodeFolders.IsInside(Folders.Select(f => f.Path).ToList(), folder))
        {
            Problem = "Choose a code folder, or a folder inside one.";
            return Task.CompletedTask;
        }

        return GrantAsync(row, [.. row.Folders.Select(f => f.Path), folder], row.Folders.FirstOrDefault(f => f.IsNewFiles)?.Path);
    }

    [RelayCommand]
    private Task RemoveFolderAsync(GrantedFolder folder) => GrantAsync(
        folder.Row,
        [.. folder.Row.Folders.Where(f => f != folder).Select(f => f.Path)],
        folder.Row.Folders.FirstOrDefault(f => f.IsNewFiles && f != folder)?.Path);

    [RelayCommand]
    private Task ToggleNewFilesAsync(GrantedFolder folder) => GrantAsync(
        folder.Row, [.. folder.Row.Folders.Select(f => f.Path)], folder.IsNewFiles ? null : folder.Path);

    private async Task GrantAsync(CodeFolderRow row, IReadOnlyList<string> folders, string? newFiles)
    {
        var grant = folders.Count == 0 ? null : new CodeFolderGrant(folders, newFiles);
        if (row.Key == EveryoneKey)
        {
            _use.Everyone = grant;
        }
        else
        {
            var (map, id) = row.Key.StartsWith(ProjectPrefix, StringComparison.Ordinal)
                ? (_use.Projects, row.Key[ProjectPrefix.Length..])
                : (_use.People, row.Key[PersonPrefix.Length..]);
            if (grant is null) map.Remove(id);
            else map[id] = grant;
        }

        await SaveAsync([.. Folders.Select(f => f.Path)], row.Key);
    }

    private async Task<bool> SaveAsync(IReadOnlyList<string> locations, string? open)
    {
        Problem = string.Empty;
        try
        {
            var problem = await admin.SaveAsync(locations, _use);
            // A refused change is gone from what is read back.
            await ReadAsync(open);
            Problem = problem ?? string.Empty;
            Changed?.Invoke(this, EventArgs.Empty);
            return problem is null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            Problem = $"Couldn't save: {ex.Message}";
            return false;
        }
    }
}
