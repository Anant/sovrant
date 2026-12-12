using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Sovrant.Desktop.Views;

public partial class TopContextBarView : UserControl
{
    public TopContextBarView()
    {
        InitializeComponent();
    }

    /// <summary>Picking a row (or Manage workspaces) closes the popover.</summary>
    private void OnWorkspacePicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => this.FindControl<Button>("WorkspacePicker")?.Flyout?.Hide();

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
