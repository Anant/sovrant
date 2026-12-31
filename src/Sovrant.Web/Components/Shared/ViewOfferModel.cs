using Sovrant.Runtime.Mcp.Views;

namespace Sovrant.Web.Components.Shared;

/// <summary>Where an integration's view in a reply stands.</summary>
public enum ViewState
{
    Asking,
    Loading,
    Shown,

    /// <summary>The person chose the text answer, or hid the view.</summary>
    TextOnly,
    Failed,
}

/// <summary>Phase 102 — one view an integration offered in a reply.</summary>
public sealed class ViewOfferModel(IntegrationView view)
{
    public IntegrationView View { get; } = view;

    public ViewState State { get; set; } = ViewState.Asking;

    /// <summary>The address the closed frame loads, once shown.</summary>
    public string? Address { get; set; }
}
