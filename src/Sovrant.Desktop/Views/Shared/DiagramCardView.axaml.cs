using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Sovrant.Desktop.ViewModels;
using Sovrant.Rendering;

namespace Sovrant.Desktop.Views.Shared;

public partial class DiagramCardView : UserControl
{
    /// <summary>Sends <em>Ask for a fix</em> to the model. Without it, as outside a chat, the button is not shown.</summary>
    public static readonly StyledProperty<ICommand?> AskForFixCommandProperty =
        AvaloniaProperty.Register<DiagramCardView, ICommand?>(nameof(AskForFixCommand));

    public DiagramCardView() => InitializeComponent();

    public ICommand? AskForFixCommand
    {
        get => GetValue(AskForFixCommandProperty);
        set => SetValue(AskForFixCommandProperty, value);
    }

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not DiagramCardViewModel card || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetValueAsync(DataFormat.Text, card.Source);
        CopyButton.Content = DiagramCardText.Copied;
        await Task.Delay(1500);
        CopyButton.Content = DiagramCardText.Copy;
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        using var bitmap = Drawing.ToBitmap(this.TryFindResource("SurfaceCard", ActualThemeVariant, out var card) && card is IBrush brush ? brush : Brushes.White);
        if (bitmap is null) return;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save image",
            SuggestedFileName = DiagramCardText.FileName,
            DefaultExtension = "png",
            FileTypeChoices = [FilePickerFileTypes.ImagePng],
        });
        if (file is null) return;

        await using var stream = await file.OpenWriteAsync();
        bitmap.Save(stream, new PngBitmapEncoderOptions());
    }

    private void OnOpenLarge(object? sender, RoutedEventArgs e)
    {
        if (DataContext is DiagramCardViewModel card && TopLevel.GetTopLevel(this) is Window owner)
            new DiagramWindow(card.Diagram, owner).Show(owner);
    }
}
