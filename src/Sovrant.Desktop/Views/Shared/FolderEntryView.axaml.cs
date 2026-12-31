using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Sovrant.Desktop.ViewModels;

namespace Sovrant.Desktop.Views.Shared;

public partial class FolderEntryView : UserControl
{
    public FolderEntryView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // This computer's folder dialog can't show the server's folders.
        Browse.IsVisible = !App.IsConnectedToServer && TopLevel.GetTopLevel(this)?.StorageProvider.CanPickFolder == true;
    }

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not FolderEntryViewModel vm || TopLevel.GetTopLevel(this) is not { } window)
            return;
        var picked = await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a folder" });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
            await vm.UseAsync(path);
    }
}
