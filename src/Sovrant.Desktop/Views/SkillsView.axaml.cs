using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Sovrant.Desktop.ViewModels;
using Sovrant.Runtime.Skills;

namespace Sovrant.Desktop.Views;

public partial class SkillsView : UserControl
{
    public SkillsView() => InitializeComponent();

    private async void OnChooseZip(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SkillsViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a skill's .zip",
            FileTypeFilter = [new FilePickerFileType("Zip") { Patterns = ["*.zip"] }],
        });
        if (picked is not [var file]) return;
        try
        {
            await using var stream = await file.OpenReadAsync();
            if (stream.CanSeek && stream.Length > SkillFileChecks.MaxZipBytes)
            {
                vm.Refuse("A zip can be up to 5 MB.");
                return;
            }
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            vm.SetZip(copy.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.Refuse(ex.Message);
        }
    }

    private async void OnChooseFolder(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SkillsViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a skill folder" });
        if (picked is [var folder] && folder.TryGetLocalPath() is { } path)
            vm.SetFolder(path);
    }

    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SkillsViewModel vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        try
        {
            if (await vm.ExportAsync() is not { } export) return;
            var target = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export skill", SuggestedFileName = export.FileName });
            if (target is null) return;
            await using var stream = await target.OpenWriteAsync();
            await stream.WriteAsync(export.Zip);
        }
        catch (Exception ex) when (ex is SkillException or IOException or UnauthorizedAccessException)
        {
            vm.Error = ex.Message;
        }
    }
}
