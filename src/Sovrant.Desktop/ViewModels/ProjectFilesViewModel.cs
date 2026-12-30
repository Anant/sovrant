using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.ChatFiles;
using Sovrant.Runtime.Folders;

namespace Sovrant.Desktop.ViewModels;

/// <summary>One row of the Files tab: a file, a folder, or the way up.</summary>
public sealed record ProjectFileItem(string Name, bool IsFolder, bool IsUp, string Meta);

/// <summary>Phase 146 step 2 - the files in a project's code folders, read only.</summary>
public sealed partial class ProjectFilesViewModel(string projectId, IProjectFiles files, IFolderService? folders) : ViewModelBase
{
    private string _path = string.Empty;
    private bool _showing;

    public ObservableCollection<string> Folders { get; } = [];
    public ObservableCollection<ProjectFileItem> Items { get; } = [];

    [ObservableProperty] private string? _folder;
    [ObservableProperty] private string _where = string.Empty;
    [ObservableProperty] private string _problem = string.Empty;
    [ObservableProperty] private bool _hasFolder;
    [ObservableProperty] private bool _hasNoFolder;
    [ObservableProperty] private string _note = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(ShowNotShown))]
    private ProjectFileItem? _selected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasText), nameof(ShowNotShown))]
    private string? _text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNotShown))]
    private bool _isReading;

    public bool HasSelection => Selected is not null;
    public bool HasText => Text is not null;
    public bool ShowNotShown => Selected is not null && Text is null && !IsReading;

    public string NoFolderText => folders?.ServerManaged == true
        ? "An admin adds code folders in Governance and says which projects use them."
        : "Add one in this project's Settings, under Folders on disk.";

    public Task LoadAsync() => OpenFolderAsync(null, string.Empty);

    partial void OnFolderChanged(string? value)
    {
        if (!_showing && value is not null)
            _ = OpenFolderAsync(value, string.Empty);
    }

    private async Task OpenFolderAsync(string? folder, string path)
    {
        Problem = string.Empty;
        Selected = null;
        Text = null;
        try
        {
            var listing = await files.ListAsync(projectId, folder, path);
            if (listing is null)
            {
                Problem = "That folder is no longer there.";
                return;
            }

            Show(listing);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            Problem = $"Couldn't list the files: {ex.Message}";
        }
    }

    private void Show(ProjectFileListing listing)
    {
        _showing = true;
        _path = listing.Path;
        HasFolder = listing.Folder is not null;
        HasNoFolder = listing.Folder is null;
        if (!Folders.SequenceEqual(listing.Folders))
        {
            Folders.Clear();
            foreach (var f in listing.Folders)
                Folders.Add(f);
        }

        Folder = listing.Folder;
        Where = listing.Folder is null
            ? string.Empty
            : string.Join(" / ", new[] { LastPart(listing.Folder) }.Concat(listing.Path.Split('/', StringSplitOptions.RemoveEmptyEntries)));
        Items.Clear();
        if (listing.Path.Length > 0)
            Items.Add(new ProjectFileItem("..", true, true, "Up"));
        foreach (var e in listing.Entries)
        {
            Items.Add(new ProjectFileItem(e.Name, e.IsFolder, false, e.IsFolder
                ? e.Items == 1 ? "1 item" : $"{e.Items} items"
                : $"{ChatFile.SizeText(e.Size)} · {e.Modified.ToLocalTime().ToString("MMM d", CultureInfo.CurrentCulture)}"));
        }

        Note = listing.Entries.Count == 0 ? "This folder is empty."
            : listing.Truncated ? $"Only the first {listing.Entries.Count} are listed." : string.Empty;
        _showing = false;
    }

    private static string LastPart(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        return trimmed[(trimmed.LastIndexOfAny(['/', '\\']) + 1)..];
    }

    private string At(string name) => _path.Length == 0 ? name : $"{_path}/{name}";

    [RelayCommand]
    private async Task SelectAsync(ProjectFileItem item)
    {
        if (item.IsFolder)
        {
            var cut = _path.LastIndexOf('/', StringComparison.Ordinal);
            await OpenFolderAsync(Folder, item.IsUp ? cut < 0 ? string.Empty : _path[..cut] : At(item.Name));
            return;
        }

        Selected = item;
        Text = null;
        Problem = string.Empty;
        IsReading = true;
        try
        {
            var content = await files.OpenAsync(projectId, Folder!, At(item.Name));
            var text = content is null ? null : await ProjectFilePreview.ReadTextAsync(content);
            // Another file may have been chosen while this one was read.
            if (Selected == item)
            {
                Text = text;
                if (content is null)
                    Problem = $"'{item.Name}' is no longer there.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            Problem = $"Couldn't read '{item.Name}': {ex.Message}";
        }
        finally
        {
            IsReading = false;
        }
    }

    /// <summary>What the Download buttons save: the chosen file, or the open folder as a .zip.</summary>
    public (string Name, Func<Task<Stream?>> Open) Download(bool wholeFolder)
    {
        var (folder, path) = (Folder!, _path);
        if (!wholeFolder)
        {
            var file = At(Selected!.Name);
            return (Selected.Name, () => files.OpenAsync(projectId, folder, file));
        }

        var name = LastPart(path.Length == 0 ? folder : path);
        return ($"{(name.Length == 0 ? "folder" : name)}.zip", () => files.ZipAsync(projectId, folder, path));
    }
}
