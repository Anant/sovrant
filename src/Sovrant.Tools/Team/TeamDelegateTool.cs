using System.Collections.Concurrent;
using System.Text.Json;
using Sovrant.Agents.Abstractions;
using Sovrant.Agents.Models;
using Sovrant.Agents.Teams;
using Sovrant.Api.Types;
using Sovrant.Runtime.Knowledge;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Tools.Team;

/// <summary>
/// Delegates a task to a team member agent. Creates the agent on first delegation
/// (lazy initialization), dispatches the task through <see cref="IOrchestrationSystem"/>,
/// and returns the result.
/// </summary>
public sealed class TeamDelegateTool : ITool
{
    private static readonly ToolDefinition s_definition = new("TeamDelegate", CreateSchema())
    {
        Description =
            "Delegates a task to a team member. The member must have been created with TeamCreate first. " +
            "Pass the member_id and a prompt describing the task. Returns the agent's output.",
    };

    private readonly ITeamRegistry _registry;
    private readonly IOrchestrationSystem _agentSystem;
    private readonly IWorkspaceService? _workspaces;
    private readonly ISessionStore? _sessions;
    private readonly Func<TeamMemberInfo, IAgent> _agentFactory;
    private readonly ConcurrentDictionary<string, byte> _initialized = new(StringComparer.Ordinal);

    public TeamDelegateTool(
        ITeamRegistry registry,
        IOrchestrationSystem agentSystem,
        Func<TeamMemberInfo, IAgent> agentFactory,
        IWorkspaceService? workspaces = null, ISessionStore? sessions = null)
    {
        _workspaces = workspaces;
        _sessions = sessions;
        _registry = registry;
        _agentSystem = agentSystem;
        _agentFactory = agentFactory;
    }

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var memberId = input.GetStringProp("member_id");
        if (string.IsNullOrWhiteSpace(memberId))
            return "Error: 'member_id' is required.";

        var prompt = input.GetStringProp("prompt");
        if (string.IsNullOrWhiteSpace(prompt))
            return "Error: 'prompt' is required.";

        var member = _registry.GetMember(memberId);
        if (member is null || !await TeamAccess.CanUseAsync(member, _registry, _workspaces, _sessions, ct).ConfigureAwait(false))
            return $"Error: no team member found with ID '{memberId}'.";

        // Lazy-create and register the agent on first delegation
        if (_initialized.TryAdd(member.Id, 0))
        {
            // Registered by id: members of different teams can have the same name.
            _agentSystem.RegisterAgent(new MemberAgent(member.Id, () => _agentFactory(_registry.GetMember(member.Id) ?? member)));
        }

        member.Status = TeamMemberStatus.Running;
        Save(member);

        AgentResult result;
        try
        {
            result = await _agentSystem.RunTaskAsync(AgentTask.Create(prompt, member.Id), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            member.Status = TeamMemberStatus.Failed;
            member.LastError = ex.Message;
            Save(member);
            throw;
        }

        if (result.Success)
        {
            member.Status = TeamMemberStatus.Completed;
            member.LastOutput = result.Output;
            member.LastError = null;

            // Phase 116 F — attribute the agent template (or member name) used.
            var slug = !string.IsNullOrWhiteSpace(member.Template) ? member.Template : member.Name;
            var scope = AttributionScope.Current;
            if (scope is not null)
                await scope.RecordAsync("agents", slug, ct).ConfigureAwait(false);
        }
        else
        {
            member.Status = TeamMemberStatus.Failed;
            member.LastError = result.Error;
            member.LastOutput = null;
        }
        Save(member);

        return result.Success
            ? result.Output
            : $"Agent error: {result.Error}";
    }


    /// <summary>The registry hands out copies, so the status is written back, unless the member was removed meanwhile.</summary>
    private void Save(TeamMemberInfo member)
    {
        if (_registry.GetMember(member.Id) is not null)
            _registry.RegisterMember(member);
    }

    /// <summary>
    /// A team member as the agent system sees it. Each task gets an agent of its own: tasks can come from several
    /// conversations at once, and one must not see what another was about.
    /// </summary>
    private sealed class MemberAgent(string id, Func<IAgent> create) : IAgent
    {
        public string Name => id;
        public Task<AgentResult> HandleAsync(AgentTask task, CancellationToken ct = default) => create().HandleAsync(task, ct);
    }

    private static JsonElement CreateSchema() => JsonElement.Parse("""
        {
            "type": "object",
            "properties": {
                "member_id": {"type": "string", "description": "The ID of the team member to delegate to."},
                "prompt":    {"type": "string", "description": "The task prompt to send to the agent."}
            },
            "required": ["member_id", "prompt"]
        }
        """);
}
