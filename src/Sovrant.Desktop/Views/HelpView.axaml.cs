using Avalonia.Controls;
using Avalonia.VisualTree;
using Sovrant.Api.Ui;
using Sovrant.Desktop.ViewModels;

namespace Sovrant.Desktop.Views;

public partial class HelpView : UserControl
{
    private HelpViewModel? _vm;

    public HelpView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Hook();
    }

    private void Hook()
    {
        if (_vm is not null)
        {
            _vm.JumpRequested -= OnJump;
            _vm.PropertyChanged -= OnViewModelChanged;
        }
        _vm = DataContext as HelpViewModel;
        if (_vm is null) return;
        _vm.JumpRequested += OnJump;
        _vm.PropertyChanged += OnViewModelChanged;
    }

    // A newly opened topic or view starts at its top.
    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HelpViewModel.Topic) or nameof(HelpViewModel.ReadAll) or nameof(HelpViewModel.IsBuiltIn))
            Scroller.ScrollToHome();
    }

    private void OnJump(HelpTopic topic) => Sections.ContainerFromItem(topic)?.BringIntoView();
}
