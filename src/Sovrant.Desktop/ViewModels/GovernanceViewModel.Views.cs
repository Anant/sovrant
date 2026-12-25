using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Runtime.Mcp.Views;
using Sovrant.Runtime.Workspaces;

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
    private async Task ChooseViewsAsync(string choice)
    {
        if (_settings is null) return;
        await _settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.IntegrationViews, choice);
        ViewMode = IntegrationViews.ModeFrom(choice);
    }

    private async Task LoadViewsAsync() =>
        ViewMode = _settings is null
            ? IntegrationViewMode.Ask
            : IntegrationViews.ModeFrom(await _settings.GetGlobalAsync(WorkspaceSettingsKeys.IntegrationViews));
}
