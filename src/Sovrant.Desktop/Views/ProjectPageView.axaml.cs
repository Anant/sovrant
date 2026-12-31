using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Sovrant.Desktop.ViewModels;

namespace Sovrant.Desktop.Views;

public partial class ProjectPageView : UserControl
{
    public ProjectPageView() => InitializeComponent();

    private async void OnAddToLibrary(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ProjectFileRow row } button && DataContext is ProjectPageViewModel vm)
            await Dialogs.AddToLibraryWindow.OpenAsync(button, System.IO.Path.GetFileName(row.Path), () => vm.ReadFileAsync(row));
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
