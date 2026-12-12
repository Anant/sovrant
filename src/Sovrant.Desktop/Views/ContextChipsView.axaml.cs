using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Sovrant.Desktop.Views;

/// <summary>Phase 149 - model, integrations and agent chips shown at chat and agent level (moved out of the top bar).</summary>
public partial class ContextChipsView : UserControl
{
    public ContextChipsView()
    {
        InitializeComponent();
        // Hosts (chat composer, agent run panels) sit under other view models; the chips always bind the app's sidebar VM.
        if (DataContext is null && App.Services is not null)
            DataContext = App.Services.GetService(typeof(Sovrant.Desktop.ViewModels.SidebarViewModel));
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
