using System.Text.Json;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Permissions;

/// <summary>What the approval card may offer for a shell command.</summary>
/// <param name="Command">The command, as it would run.</param>
/// <param name="CannotRemember">Why only <b>Allow once</b> is offered, or null when it can be remembered.</param>
/// <param name="AlwaysPrefix">For admins: what "Always allow commands starting with" would add, or null.</param>
public sealed record CommandApprovalOptions(string Command, string? CannotRemember, string? AlwaysPrefix);

/// <summary>What is known about a command before anyone is asked.</summary>
internal sealed record CommandApproval(CommandApprovalOptions Options, bool IsAllowed, string? UserId, string? SessionId);

/// <summary>
/// Skips the question for a command that was allowed before, and remembers new answers (Phase 161, part C).
/// Runs after governance, so a deny rule or "ask each time" always wins over anything remembered.
/// </summary>
internal sealed class CommandApprovalGate(
    IRememberedApprovalStore approvals,
    ISessionStore sessions,
    IUserService users,
    ILiveSettings<GovernanceConfig> governance,
    IWorkspaceSettingsStore settings,
    LiveSettingsRegistry liveSettings)
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>Null when the tool runs no shell command.</summary>
    internal async Task<CommandApproval?> CheckAsync(string toolName, JsonElement input, bool asksEachTime, CancellationToken ct)
    {
        if (!ToolPaths.IsShellTool(toolName) || input.ValueKind != JsonValueKind.Object)
            return null;
        if (ToolPaths.GetCommandText(input.ToString()) is not { } command)
            return null;

        var sessionId = SessionContext.Current?.SessionId ?? TurnContext.Current?.SessionId;
        var userId = SessionContext.Current?.OwnerUserId ?? TurnContext.Current?.OwnerUserId ?? AmbientPrincipal.Current?.UserId;
        if (string.IsNullOrEmpty(userId) && !string.IsNullOrEmpty(sessionId))
            userId = await sessions.GetOwnerAsync(sessionId, ct).ConfigureAwait(false);

        // REPL runs program code, which has no command to recognise again.
        var problem = asksEachTime ? "A command rule asks about this every time."
            : string.Equals(toolName, "REPL", StringComparison.OrdinalIgnoreCase) ? "Code is asked about every time. It can't be remembered."
            : RememberableCommand.GetProblem(command);
        if (problem is not null || string.IsNullOrEmpty(userId))
            return new(new(command, problem ?? "There is nobody to remember this for.", null), IsAllowed: false, userId, sessionId);

        if (governance.Current.AlwaysAllowedCommands.Any(prefix => RememberableCommand.IsMatch(command, prefix)))
            return new(new(command, null, null), IsAllowed: true, userId, sessionId);

        // Without a conversation only the approvals for every conversation count.
        var remembered = await approvals.ListAsync(userId, sessionId ?? string.Empty, ct).ConfigureAwait(false);
        if (remembered.Any(a => a.Kind == RememberedApprovalKind.Command && RememberableCommand.IsSame(command, a.Value)))
            return new(new(command, null, null), IsAllowed: true, userId, sessionId);

        var isAdmin = (await users.GetAsync(userId, ct).ConfigureAwait(false))?.Role is { } role
            && string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase);
        return new(new(command, null, isAdmin ? RememberableCommand.SuggestPrefix(command) : null), IsAllowed: false, userId, sessionId);
    }

    /// <summary>Keeps the answer. An answer that was not on offer counts for this call only.</summary>
    internal async Task RememberAsync(CommandApproval approval, ConfirmationDecision decision, CancellationToken ct)
    {
        if (approval.Options.CannotRemember is not null || approval.UserId is null)
            return;

        var command = approval.Options.Command.Trim();
        switch (decision)
        {
            case ConfirmationDecision.AllowForChat when !string.IsNullOrEmpty(approval.SessionId):
                await approvals.AddAsync(approval.UserId, approval.SessionId, RememberedApprovalKind.Command, command, ct: ct).ConfigureAwait(false);
                break;

            case ConfirmationDecision.AllowForHour:
                await approvals.AddAsync(approval.UserId, null, RememberedApprovalKind.Command, command, Hour, ct).ConfigureAwait(false);
                break;

            case ConfirmationDecision.AlwaysAllow when approval.Options.AlwaysPrefix is { } prefix:
                // Read again: another card or the Governance screen may have changed the list meanwhile.
                const string Key = WorkspaceSettingsKeys.GovernanceAlwaysAllowedCommands;
                var current = WorkspaceSettingsResolver.ReadStoredList<string>(settings, Key);
                if (!current.Contains(prefix))
                {
                    await settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, Key, JsonSerializer.Serialize(current.Append(prefix)), ct).ConfigureAwait(false);
                    liveSettings.ReloadAll();
                }
                break;
        }
    }
}
