using System.Text.Json;
using Sovrant.Agents.Abstractions;
using Sovrant.Agents.Teams;
using Sovrant.Api.Types;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Tools.Team;

/// <summary>Removes a team member agent and cancels any in-flight tasks.</summary>
public sealed class TeamDeleteTool : ITool
{
    private static readonly ToolDefinition s_definition = new("TeamDelete", CreateSchema())
    {
        Description = "Removes a team member by ID and cancels any running tasks.",
    };

    private readonly ITeamRegistry _registry;
    private readonly IOrchestrationSystem _agentSystem;

    private readonly IWorkspaceService? _workspaces;
    private readonly ISessionStore? _sessions;

    public TeamDeleteTool(
        ITeamRegistry registry, IOrchestrationSystem agentSystem,
        IWorkspaceService? workspaces = null, ISessionStore? sessions = null)
    {
        _workspaces = workspaces;
        _sessions = sessions;
        _registry = registry;
        _agentSystem = agentSystem;
    }

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var memberId = input.GetStringProp("member_id");
        if (string.IsNullOrWhiteSpace(memberId))
            return "Error: 'member_id' is required.";

        var member = _registry.GetMember(memberId);
        if (member is null || !await TeamAccess.CanUseAsync(member, _registry, _workspaces, _sessions, ct).ConfigureAwait(false))
            return $"Error: no team member found with ID '{memberId}'.";

        // Cancel any running task for this member
        _agentSystem.CancelTask(memberId);

        _registry.RemoveMember(memberId);

        return JsonSerializer.Serialize(new
        {
            member_id = memberId,
            name = member.Name,
            status = "deleted",
        });
    }


    private static JsonElement CreateSchema() => JsonElement.Parse("""
        {
            "type": "object",
            "properties": {
                "member_id": {"type": "string", "description": "The ID of the team member to remove."}
            },
            "required": ["member_id"]
        }
        """);
}
