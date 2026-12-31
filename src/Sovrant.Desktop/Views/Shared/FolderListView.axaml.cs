using Avalonia;
using Avalonia.Controls;
using Sovrant.Desktop.ViewModels;

namespace Sovrant.Desktop.Views.Shared;

public partial class FolderListView : UserControl
{
    public FolderListView() => InitializeComponent();

    // Read each time it is shown: a card in a chat may have added a folder since.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        (DataContext as FolderListViewModel)?.LoadCommand.Execute(null);
    }
}
