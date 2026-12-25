using CommunityToolkit.Mvvm.ComponentModel;

namespace Sovrant.Desktop.ViewModels;

public partial class MessageViewModel
{
    /// <summary>What to ask next (Phase 150); set only on the last reply of the chat, once it has arrived.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFollowUps))]
    private IReadOnlyList<string> _followUps = [];

    public bool HasFollowUps => FollowUps.Count > 0;
}
