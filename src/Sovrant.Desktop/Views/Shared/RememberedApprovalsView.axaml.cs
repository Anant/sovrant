using Avalonia;
using Avalonia.Controls;
using Sovrant.Desktop.ViewModels;

namespace Sovrant.Desktop.Views.Shared;

public partial class RememberedApprovalsView : UserControl
{
    public RememberedApprovalsView() => InitializeComponent();

    // Read each time it is shown: a card in a chat may have added something since.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as RememberedApprovalsViewModel)?.LoadCommand.Execute(null);
    }
}
