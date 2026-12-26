using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Sovrant.Desktop.ViewModels;

namespace Sovrant.Desktop.Views;

public partial class LibraryView : UserControl
{
    public LibraryView() => InitializeComponent();

    private async Task<IReadOnlyList<LibraryFile>> PickAsync(LibraryViewModel vm, bool many)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return [];
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = many ? "Upload documents" : "Replace the file",
            AllowMultiple = many,
            FileTypeFilter = [new FilePickerFileType("Documents") { Patterns = vm.Extensions.Select(e => "*" + e).ToList() }],
        });
        return picked.Select(f => new LibraryFile(f.Name, () => LibraryViewModel.ReadFileAsync(f.Name, f.OpenReadAsync))).ToList();
    }

    private async void OnChooseFiles(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryViewModel vm && await PickAsync(vm, many: true) is { Count: > 0 } files)
            vm.SetFiles(files);
    }

    private async void OnReplace(object? sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryViewModel vm && await PickAsync(vm, many: false) is [var file])
            await vm.ReplaceAsync(file);
    }
}
