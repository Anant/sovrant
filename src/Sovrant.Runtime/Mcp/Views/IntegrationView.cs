namespace Sovrant.Runtime.Mcp.Views;

/// <summary>Phase 102 — a screen an integration offers to show for one tool call (MCP Apps).</summary>
/// <param name="Server">The integration's name.</param>
/// <param name="ToolName">The tool that was called.</param>
/// <param name="Address">The <c>ui://</c> address of the screen on that integration.</param>
/// <param name="InputJson">What the tool was called with.</param>
/// <param name="ResultJson">What it answered, as the integration sent it.</param>
public sealed record IntegrationView(string Server, string ToolName, string Address, string InputJson, string ResultJson);

/// <summary>The page behind a view, and the only addresses it may load from.</summary>
public sealed record ViewDocument(string Html, IReadOnlyList<string> ConnectDomains, IReadOnlyList<string> ResourceDomains);

/// <summary>Governance's choice for views from integrations.</summary>
public enum IntegrationViewMode
{
    /// <summary>Ask each person the first time. The default.</summary>
    Ask,

    /// <summary>Never offered; the text answer only.</summary>
    Off,

    /// <summary>Shown without asking.</summary>
    Always,
}
