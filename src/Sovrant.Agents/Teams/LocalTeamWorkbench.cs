using Sovrant.Agents.Orchestration;
using Sovrant.Agents.Swarm;

namespace Sovrant.Agents.Teams;

/// <summary><see cref="ITeamWorkbench"/> on this computer's own teams and orchestrator.</summary>
public sealed class LocalTeamWorkbench(ITeamRegistry registry, ISwarmConfigStore defaults, IServiceProvider services) : ITeamWorkbench
{
    public Task<IReadOnlyList<TeamWithMembers>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TeamWithMembers>>(
            [.. registry.ListTeams().Select(t => new TeamWithMembers(t, registry.GetTeamMembers(t.Id)))]);

    public Task<TeamInfo> CreateAsync(TeamInfo team, CancellationToken ct = default)
    {
        registry.CreateTeam(team);
        return Task.FromResult(team);
    }

    public Task AddMemberAsync(TeamMemberInfo member, CancellationToken ct = default)
    {
        registry.RegisterMember(member);
        return Task.CompletedTask;
    }

    public Task RemoveTeamAsync(string teamId, CancellationToken ct = default)
    {
        registry.RemoveTeam(teamId);
        return Task.CompletedTask;
    }

    public Task RemoveMemberAsync(string teamId, string memberId, CancellationToken ct = default)
    {
        registry.RemoveMember(memberId);
        return Task.CompletedTask;
    }

    public Task<bool> SaveProfileAsync(string teamId, TeamRunProfile profile, CancellationToken ct = default) =>
        Task.FromResult(registry.UpdateTeamRunProfile(teamId, profile));

    public async Task<TeamRunOutcome> RunAsync(EnsembleRunRequest request, CancellationToken ct = default)
    {
        // Looked up when needed: the orchestrator pulls in the whole engine.
        var orchestrator = (IAgentOrchestrator)services.GetService(typeof(IAgentOrchestrator))!;
        var result = await orchestrator.RunAsync(request, ct).ConfigureAwait(false);
        return new(result.SwarmResult.Status.ToString(), result.SwarmResult.CombinedOutput);
    }

    public Task<SwarmConfig> GetDefaultsAsync(CancellationToken ct = default) => defaults.GetAsync(ct: ct);

    public Task SaveDefaultsAsync(SwarmConfig config, CancellationToken ct = default) => defaults.SetAsync(string.Empty, config, ct);
}
