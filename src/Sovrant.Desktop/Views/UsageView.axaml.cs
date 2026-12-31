using Avalonia;
using Avalonia.Controls;
using Sovrant.Desktop.ViewModels;

namespace Sovrant.Desktop.Views;

public partial class UsageView : UserControl
{
    public UsageView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // The page's view model lives on between visits, so read the figures again each time it is shown.
        if (DataContext is UsageViewModel usage) _ = usage.LoadAsync();
    }
}
