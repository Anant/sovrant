using Sovrant.Agents.Templates;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Storage;

namespace Sovrant.Agents.Shared;

/// <summary>
/// What the Agents page does with agent definitions and their runs: here on this computer, or on a Sovrant
/// Server (Phase 146 step 4).
/// </summary>
public interface IAgentWorkbench
{
    Task<IReadOnlyList<AgentTemplate>> ListAsync(CancellationToken ct = default);

    /// <summary>Adds or changes a definition. Admins only.</summary>
    Task SaveAsync(AgentTemplate template, CancellationToken ct = default);

    /// <summary>Removes a definition, or the changes made to a built-in one. Admins only.</summary>
    Task DeleteAsync(string name, CancellationToken ct = default);

    /// <summary>
    /// Runs one agent on one prompt and waits for its answer. What a server asks during the run is put to
    /// <paramref name="asks"/>, so the page that started it can show it.
    /// </summary>
    Task<AdHocAgentRunResult> RunAsync(
        string name, string prompt, string workspaceId, string? projectId, string userId, string? folderId = null,
        IToolConfirmationHandler? asks = null, CancellationToken ct = default);

    Task<IReadOnlyList<AgentRunRecord>> RunsAsync(AgentRunFilter? filter = null, int limit = 50, CancellationToken ct = default);

    /// <summary>Shows a run to teammates, or hides it. Only its owner can.</summary>
    Task SetRunPrivacyAsync(string runId, string userId, bool isPrivate, CancellationToken ct = default);
}
