using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Desktop.ViewModels;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Desktop.Views.Dialogs;

/// <summary>Phase 169 - copies an artifact into the Library. The person picks who can use it; agents never do this.</summary>
public partial class AddToLibraryWindow : Window
{
    private readonly string _fileName = string.Empty;
    private readonly Func<Task<byte[]>>? _read;
    private readonly ILibraryService? _library;
    private readonly LibraryAudienceViewModel _audience = new();
    private LibraryPlace? _place;

    public AddToLibraryWindow()
    {
        InitializeComponent();
        Audience.DataContext = _audience;
    }

    public AddToLibraryWindow(string fileName, Func<Task<byte[]>> read, ILibraryService library) : this()
    {
        _fileName = fileName;
        _read = read;
        _library = library;
        Heading.Text = $"Add “{fileName}” to Library";
        Add.IsEnabled = false;
    }

    /// <summary>Whether a file of this name can be offered: its text can be read and this app holds the Library.</summary>
    public static bool Supports(string? fileName) =>
        !App.IsConnectedToServer
        && App.Services?.GetService<ILibraryService>() is { } library
        && library.Extensions.Contains(Path.GetExtension(fileName ?? string.Empty), StringComparer.OrdinalIgnoreCase);

    /// <summary>Opens the window over whatever <paramref name="from"/> is in.</summary>
    public static async Task OpenAsync(Visual from, string fileName, Func<Task<byte[]>> read)
    {
        if (from.FindAncestorOfType<Window>(includeSelf: true) is not { } owner
            || App.Services?.GetService<ILibraryService>() is not { } library)
            return;
        var window = new AddToLibraryWindow(fileName, read, library);
        var shown = window.ShowDialog(owner);
        await window.LoadAsync();
        await shown;
    }

    internal async Task LoadAsync()
    {
        var context = App.Services!.GetRequiredService<ActiveContextViewModel>();
        _place = await LibraryPlace.LoadAsync(_library!, App.Services!.GetRequiredService<IWorkspaceService>(),
            App.Services!.GetRequiredService<IProjectService>(), App.SovrantUserId, context.ActiveWorkspaceId);
        if (_place is null)
        {
            Fail("You aren't a member of this workspace.");
            return;
        }
        _audience.Show(_place, LibraryAudience.JustMe, context.ActiveProjectId);
        Add.IsEnabled = true;
    }

    private void Fail(string message)
    {
        Error.Text = message;
        Error.IsVisible = true;
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    private async void OnAdd(object? sender, RoutedEventArgs e)
    {
        if (_read is null || _library is null || _place is null) return;
        if (Equals(Add.Content, "Done"))
        {
            Close();
            return;
        }
        Add.IsEnabled = false;
        Error.IsVisible = false;
        try
        {
            await _library.AddDocumentAsync(_place.Viewer, _audience.Value, _fileName, await _read(), "artifact");
            Heading.Text = "Added to the Library";
            Lead.Text = $"Agents can search “{_fileName}” now.";
            Choice.IsVisible = false;
            Cancel.IsVisible = false;
            Add.Content = "Done";
        }
#pragma warning disable CA1031 // shown in the window: a file that can't be read or kept is for the person to sort out
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail(ex is LibraryException ? ex.Message : $"Couldn't add the file: {ex.Message}");
        }
#pragma warning restore CA1031
        Add.IsEnabled = true;
    }
}
