using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Mcp.Views;

namespace Sovrant.Desktop.ViewModels;

/// <summary>Phase 102 — whether integrations may show their own screens in chats.</summary>
public partial class GovernanceViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AreViewsOff))]
    [NotifyPropertyChangedFor(nameof(AreViewsAsked))]
    [NotifyPropertyChangedFor(nameof(AreViewsShown))]
    private IntegrationViewMode _viewMode;

    public bool AreViewsOff => ViewMode == IntegrationViewMode.Off;
    public bool AreViewsAsked => ViewMode == IntegrationViewMode.Ask;
    public bool AreViewsShown => ViewMode == IntegrationViewMode.Always;

    [RelayCommand]
    private Task ChooseViewsAsync(string choice)
    {
        ViewMode = IntegrationViews.ModeFrom(choice);
        return SaveConfigAsync();
    }
}
