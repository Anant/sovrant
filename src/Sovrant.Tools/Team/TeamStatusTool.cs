using System.Text.Json;
using Sovrant.Agents.Teams;
using Sovrant.Api.Types;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Tools.Team;

/// <summary>Returns the status of one or all team members.</summary>
public sealed class TeamStatusTool : ITool
{
    private static readonly ToolDefinition s_definition = new("TeamStatus", CreateSchema())
    {
        Description =
            "Shows the status of team members. Pass a member_id for one member, " +
            "or omit it to see all members.",
    };

    private readonly ITeamRegistry _registry;

    private readonly IWorkspaceService? _workspaces;
    private readonly ISessionStore? _sessions;

    public TeamStatusTool(ITeamRegistry registry, IWorkspaceService? workspaces = null, ISessionStore? sessions = null)
    {
        _registry = registry;
        _workspaces = workspaces;
        _sessions = sessions;
    }

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var memberId = GetStringOrNull(input, "member_id");

        IReadOnlyList<TeamMemberInfo> members;
        if (memberId is not null)
        {
            var member = _registry.GetMember(memberId);
            if (member is null || !await TeamAccess.CanUseAsync(member, _registry, _workspaces, _sessions, ct).ConfigureAwait(false))
                return $"Error: no team member found with ID '{memberId}'.";
            members = [member];
        }
        else
        {
            var visible = new List<TeamMemberInfo>();
            foreach (var each in _registry.GetAllMembers())
            {
                if (await TeamAccess.CanUseAsync(each, _registry, _workspaces, _sessions, ct).ConfigureAwait(false))
                    visible.Add(each);
            }
            members = visible;
        }

        var result = members.Select(m => new
        {
            id = m.Id,
            name = m.Name,
            role = m.Role.ToString(),
            status = m.Status.ToString(),
            created_at = m.CreatedAt,
            last_output = m.LastOutput is { Length: > 200 }
                ? m.LastOutput[..200] + "..."
                : m.LastOutput,
            last_error = m.LastError,
        });

        return JsonSerializer.Serialize(result);
    }

    private static string? GetStringOrNull(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) ? v.GetString() : null;

    private static JsonElement CreateSchema() => JsonElement.Parse("""
        {
            "type": "object",
            "properties": {
                "member_id": {"type": "string", "description": "Optional member ID. If omitted, returns all members."}
            }
        }
        """);
}
