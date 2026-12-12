using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Sovrant.Desktop.Views;

public partial class ProjectPageView : UserControl
{
    public ProjectPageView() => InitializeComponent();

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
