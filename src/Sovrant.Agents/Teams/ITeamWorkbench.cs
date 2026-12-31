using Sovrant.Agents.Orchestration;
using Sovrant.Agents.Swarm;

namespace Sovrant.Agents.Teams;

/// <summary>
/// What the Orchestration page does with teams and swarm defaults: here on this computer, or on a Sovrant Server
/// (Phase 146 step 4).
/// </summary>
public interface ITeamWorkbench
{
    Task<IReadOnlyList<TeamWithMembers>> ListAsync(CancellationToken ct = default);

    /// <summary>Adds a team and returns it with the id it was given.</summary>
    Task<TeamInfo> CreateAsync(TeamInfo team, CancellationToken ct = default);

    Task AddMemberAsync(TeamMemberInfo member, CancellationToken ct = default);

    Task RemoveTeamAsync(string teamId, CancellationToken ct = default);

    Task RemoveMemberAsync(string teamId, string memberId, CancellationToken ct = default);

    /// <summary>Saves how the team runs. False when there is no such team.</summary>
    Task<bool> SaveProfileAsync(string teamId, TeamRunProfile profile, CancellationToken ct = default);

    /// <summary>Runs the team on a goal and waits for the result.</summary>
    Task<TeamRunOutcome> RunAsync(EnsembleRunRequest request, CancellationToken ct = default);

    Task<SwarmConfig> GetDefaultsAsync(CancellationToken ct = default);

    /// <summary>Changes the swarm defaults. Admins only on a server.</summary>
    Task SaveDefaultsAsync(SwarmConfig config, CancellationToken ct = default);
}

public sealed record TeamWithMembers(TeamInfo Team, IReadOnlyList<TeamMemberInfo> Members);

public sealed record TeamRunOutcome(string Status, string Output);
