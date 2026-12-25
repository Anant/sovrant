using Sovrant.Desktop.Views.Shared;
using Sovrant.Runtime.Conversation;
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
            App.SovrantUserId, ViewCardView.Unavailable(), CallFor(SessionId));
        msg.Views.Add(card);
        _ = card.ShowIfAllowedAsync(_viewMode);
    }

    // Run as the conversation the view is in, so its permission mode and rules apply to what the view asks for.
    private ViewCallHandler CallFor(string sessionId) => async (server, toolName, argumentsJson, approve) =>
    {
        if (App.Services?.GetService(typeof(IntegrationViewActions)) is not IntegrationViewActions actions)
            return IntegrationViewActions.Refusal("This app can't do that here.");
        var pooled = await _sessionPool.GetOrCreateAsync(sessionId, agentSystemPrompt: _agentSystemPrompt, agentName: AgentName);
        using var _scope = SessionContext.Push(pooled.Config);
        return await actions.CallAsync(server, toolName, argumentsJson, sessionId, approve);
    };
}
