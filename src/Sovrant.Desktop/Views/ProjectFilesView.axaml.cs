using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Sovrant.Desktop.ViewModels;
using Sovrant.Runtime.Folders;

namespace Sovrant.Desktop.Views;

public partial class ProjectFilesView : UserControl
{
    public ProjectFilesView() => InitializeComponent();

    private void OnDownloadFile(object? sender, RoutedEventArgs e) => _ = SaveAsync(wholeFolder: false);

    private void OnDownloadFolder(object? sender, RoutedEventArgs e) => _ = SaveAsync(wholeFolder: true);

    private async Task SaveAsync(bool wholeFolder)
    {
        if (DataContext is not ProjectFilesViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
            return;
        var (name, open) = vm.Download(wholeFolder);
        try
        {
            var target = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = name, ShowOverwritePrompt = true });
            if (target is null)
                return;
            await using var content = await open();
            if (content is null)
            {
                vm.Problem = $"'{name}' is no longer there.";
                return;
            }

            await using var copy = await target.OpenWriteAsync();
            await content.CopyToAsync(copy);
        }
        catch (ProjectFileException ex)
        {
            vm.Problem = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            vm.Problem = $"Couldn't save '{name}': {ex.Message}";
        }
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
