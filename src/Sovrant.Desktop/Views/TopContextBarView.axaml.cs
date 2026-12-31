using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Sovrant.Desktop.Views;

public partial class TopContextBarView : UserControl
{
    public TopContextBarView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Picking a row (or Manage workspaces) closes the popover. Closing is posted, not done inside the click: hiding the
    /// popover detaches its rows, which clears each row's command parameter before the command has run, so the pick
    /// arrived empty and the workspace silently stayed on Personal.
    /// </summary>
    private void OnWorkspacePicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => this.FindControl<Button>("WorkspacePicker")?.Flyout?.Hide(),
            Avalonia.Threading.DispatcherPriority.Background);

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
