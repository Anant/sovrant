using System.ComponentModel;
using System.Collections.Specialized;
using Avalonia.Controls;
using Sovrant.Desktop.ViewModels;

namespace Sovrant.Desktop.Views;

public partial class HistoryView : UserControl
{
    private HistoryViewModel? _vm;
    private bool _scrollToTopWhenRowsArrive;

    public HistoryView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Hook();
    }

    // Going to another page starts at its first row. (Before, the list stayed scrolled to where it was, so page 2
    // opened part-way down.) A refresh that keeps the page, such as after a delete, keeps the scroll position.
    private void Hook()
    {
        if (_vm is not null)
        {
            _vm.Paging.PropertyChanged -= OnPagingChanged;
            _vm.Rows.CollectionChanged -= OnRowsChanged;
        }
        _vm = DataContext as HistoryViewModel;
        if (_vm is null) return;
        _vm.Paging.PropertyChanged += OnPagingChanged;
        _vm.Rows.CollectionChanged += OnRowsChanged;
    }

    private void OnPagingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "Page") _scrollToTopWhenRowsArrive = true;
    }

    private void OnRowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_scrollToTopWhenRowsArrive || e.Action != NotifyCollectionChangedAction.Add) return;
        _scrollToTopWhenRowsArrive = false;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => RowsScroller.ScrollToHome(), Avalonia.Threading.DispatcherPriority.Background);
    }
}
