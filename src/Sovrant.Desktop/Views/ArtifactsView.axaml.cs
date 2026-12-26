using Avalonia.Controls;
using Avalonia.Interactivity;
using Sovrant.Desktop.ViewModels;

namespace Sovrant.Desktop.Views;

public partial class ArtifactsView : UserControl
{
    public ArtifactsView()
    {
        InitializeComponent();
    }

    private async void OnAddToLibrary(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ArtifactItemViewModel file } button)
            await AddAsync(button, file);
    }

    private async void OnAddSelectedToLibrary(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button && DataContext is ArtifactsViewModel { SelectedArtifact: { IsFolder: false } file })
            await AddAsync(button, file);
    }

    private static Task AddAsync(Button from, ArtifactItemViewModel file) =>
        Dialogs.AddToLibraryWindow.OpenAsync(from, file.FileName, () => File.ReadAllBytesAsync(file.FullDiskPath));
}
