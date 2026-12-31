using System.Text.Json;
using Sovrant.Runtime.Folders;

namespace Sovrant.Runtime.Permissions;

/// <summary>
/// The user's decision when a tool requests confirmation.
/// </summary>
public enum ConfirmationDecision
{
    /// <summary>The tool is denied for this call.</summary>
    Deny = 0,
    /// <summary>The tool is approved for this single call only.</summary>
    AllowOnce = 1,
    /// <summary>
    /// The tool is approved for this call AND every subsequent call to the
    /// same tool name within the current turn. Phase 87 Track E — used for
    /// "always allow Artifact for this turn" UI affordances.
    /// </summary>
    AllowForTurn = 2,
    /// <summary>This command may run again in this conversation without asking (Phase 161).</summary>
    AllowForChat = 3,
    /// <summary>This command may run again without asking for an hour, in every conversation of this person.</summary>
    AllowForHour = 4,
    /// <summary>Commands that start like this one never ask again, for everyone. Admins only.</summary>
    AlwaysAllow = 5,
}

/// <summary>
/// Handles interactive user confirmation for tools that require it.
/// Implementations should prompt the user and return the user's decision.
/// </summary>
public interface IToolConfirmationHandler
{
    /// <summary>
    /// Asks the user whether to allow execution of the specified tool.
    /// </summary>
    /// <param name="toolName">The tool requesting confirmation.</param>
    /// <param name="input">The tool's input parameters.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The user's decision.</returns>
    Task<ConfirmationDecision> RequestConfirmationAsync(string toolName, JsonElement input, CancellationToken ct);

    /// <summary>
    /// Asks whether a shell command may run, with the choices to remember the answer (Phase 161).
    /// Hosts that do not offer those ask the plain question.
    /// </summary>
    Task<ConfirmationDecision> RequestCommandAsync(string toolName, JsonElement input, CommandApprovalOptions options, CancellationToken ct) =>
        RequestConfirmationAsync(toolName, input, ct);

    /// <summary>
    /// Asks whether a tool may use a folder that is not allowed yet, or where a new file should go.
    /// Hosts that have no such question decline, and the tool call is refused.
    /// </summary>
    Task<FolderAnswer> RequestFolderAsync(FolderRequest request, CancellationToken ct) => Task.FromResult(FolderAnswer.Declined);

    /// <summary>
    /// Shows a plan and asks whether to run it (Phase 152). Null when there is nobody to ask, which is not the same as
    /// a person who refused.
    /// </summary>
    Task<PlanAnswer?> RequestPlanAsync(PlanRequest request, CancellationToken ct) => Task.FromResult<PlanAnswer?>(null);
}

/// <summary>
/// Default handler that denies all confirmation requests.
/// Used in non-interactive contexts (server, CI).
/// </summary>
public sealed class DenyAllConfirmationHandler : IToolConfirmationHandler
{
    public Task<ConfirmationDecision> RequestConfirmationAsync(string toolName, JsonElement input, CancellationToken ct)
        => Task.FromResult(ConfirmationDecision.Deny);
}
