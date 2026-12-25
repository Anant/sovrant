using Sovrant.Desktop.Views.Shared;
using Sovrant.Runtime.Mcp.Views;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Desktop.ViewModels;

/// <summary>Phase 102 — views from integrations. Connected to a server, the server runs the integrations and none are offered.</summary>
public partial class ChatViewModel
{
    private IntegrationViewMode _viewMode;

    private async Task<bool> ReadViewModeAsync(CancellationToken ct)
    {
        var settings = App.Services?.GetService(typeof(IWorkspaceSettingsStore)) as IWorkspaceSettingsStore;
        _viewMode = settings is null
            ? IntegrationViewMode.Ask
            : IntegrationViews.ModeFrom(await settings.GetGlobalAsync(WorkspaceSettingsKeys.IntegrationViews, ct).ConfigureAwait(false));
        return _viewMode != IntegrationViewMode.Off;
    }

    private void OfferView(IntegrationView view, MessageViewModel msg)
    {
        if (App.Services?.GetService(typeof(IntegrationViews)) is not IntegrationViews views) return;
        var card = new ViewCardViewModel(view, views.LoadAsync,
            App.Services.GetService(typeof(IUserPreferenceStore)) as IUserPreferenceStore,
            App.SovrantUserId, ViewCardView.Unavailable());
        msg.Views.Add(card);
        _ = card.ShowIfAllowedAsync(_viewMode);
    }
}
