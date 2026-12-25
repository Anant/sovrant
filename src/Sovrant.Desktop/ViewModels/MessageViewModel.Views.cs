using System.Collections.ObjectModel;

namespace Sovrant.Desktop.ViewModels;

public partial class MessageViewModel
{
    /// <summary>Views integrations offered with this reply (Phase 102).</summary>
    public ObservableCollection<ViewCardViewModel> Views { get; } = [];
}
