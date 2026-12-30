using Sovrant.Agents.Teams;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Tools.Team;

/// <summary>
/// The rule the server's team routes follow, for the team tools: a team belongs to its workspace's members (and to
/// whoever made it). Admins, and work that names no person, reach every team.
/// </summary>
internal static class TeamAccess
{
    internal static async Task<bool> CanUseAsync(
        TeamInfo? team, IWorkspaceService? workspaces, ISessionStore? sessions, CancellationToken ct)
    {
        if (AmbientPrincipal.Current?.IsAdmin == true
            || await ChatOwner.GetAsync(sessions, ct).ConfigureAwait(false) is not { Length: > 0 } user
            || workspaces is null)
            return true;

        if (team is null)
            return false;

        return string.Equals(team.CreatedBy, user, StringComparison.Ordinal)
            || string.Equals(team.WorkspaceId, WorkspaceIdentity.DefaultPersonalFor(user), StringComparison.Ordinal)
            || (team.WorkspaceId.Length > 0
                && await workspaces.IsMemberAsync(team.WorkspaceId, user, ct).ConfigureAwait(false));
    }

    internal static Task<bool> CanUseAsync(
        TeamMemberInfo member, ITeamRegistry registry, IWorkspaceService? workspaces, ISessionStore? sessions,
        CancellationToken ct) =>
        CanUseAsync(member.TeamId is null ? null : registry.GetTeam(member.TeamId), workspaces, sessions, ct);
}
