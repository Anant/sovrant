using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Sovrant.Runtime.Session;

namespace Sovrant.Desktop.Views.Dialogs;

/// <summary>Phase 152 — saves the version of the conversation on screen as a file. The file is not protected, and says so.</summary>
public partial class ExportWindow : Window
{
    private readonly string _title = string.Empty;
    private readonly Func<ExportFormat, bool, Task<string>>? _write;

    public ExportWindow()
    {
        InitializeComponent();
        ShowWarning();
    }

    public ExportWindow(string title, Func<ExportFormat, bool, Task<string>> write) : this()
    {
        _title = title;
        _write = write;
        Heading.Text = $"Export “{title}”";
    }

    private void OnIncludeWorkChanged(object? sender, RoutedEventArgs e) => ShowWarning();

    private void ShowWarning() => Warning.Text = "The file is not protected by Sovrant. Anyone you give it to can read it. "
        + (IncludeWork.IsChecked == true ? "Results can hold file contents and addresses." : "Passwords and keys Sovrant recognises are removed.");

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (_write is null) return;
        try
        {
            var format = Json.IsChecked == true ? ExportFormat.Json : ExportFormat.Markdown;
            var type = format == ExportFormat.Json
                ? new FilePickerFileType("JSON") { Patterns = ["*.json"] }
                : new FilePickerFileType("Markdown") { Patterns = ["*.md"] };
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export conversation",
                SuggestedFileName = ConversationExport.FileName(_title, format),
                DefaultExtension = format == ExportFormat.Json ? "json" : "md",
                FileTypeChoices = [type],
            });
            if (file is null) return;

            var text = await _write(format, IncludeWork.IsChecked == true);
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(text);
            await writer.FlushAsync();
            Close();
        }
#pragma warning disable CA1031 // shown in the window: a file that can't be written is for the person to sort out
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error.Text = $"Couldn't export the conversation: {ex.Message}";
            Error.IsVisible = true;
        }
#pragma warning restore CA1031
    }
}
