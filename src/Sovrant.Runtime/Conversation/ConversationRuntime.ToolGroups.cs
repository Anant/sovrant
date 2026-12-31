using Sovrant.Api.Types;
using Sovrant.Runtime.Tools;

namespace Sovrant.Runtime.Conversation;

// Related tools are sent to the model as a group, and only when the chat needs them.
public sealed partial class ConversationRuntime
{
    private ToolGroupState _toolGroups = new();
    private string _savedToolGroups = string.Empty;

    /// <summary>
    /// False for an agent with its own list of tools: it has all of them from the start. A group turned off in the
    /// chat stays off for it too.
    /// </summary>
    internal bool LoadsToolGroups { get; init; } = true;

    private async Task ReadToolGroupsAsync(CancellationToken ct)
    {
        _savedToolGroups = await _sessionStore.GetToolGroupsAsync(_sessionId, ct).ConfigureAwait(false) ?? string.Empty;
        _toolGroups = ToolGroupState.Parse(_savedToolGroups);
    }

    /// <summary>Takes over what the person chose since the last message.</summary>
    private void ApplyToolGroupChoices()
    {
        if (SessionContext.Current?.ToolGroups is { } chosen)
            _toolGroups.Choose(chosen);
    }

    private async Task SaveToolGroupsAsync(CancellationToken ct)
    {
        var state = _toolGroups.ToString();
        if (state == _savedToolGroups) return;
        await _sessionStore.SetToolGroupsAsync(_sessionId, state, _ownerUserId, ct).ConfigureAwait(false);
        _savedToolGroups = state;
    }

    /// <summary>Drops the groups that aren't needed yet, and offers the model the tool that loads them.</summary>
    private List<ToolDefinition> ApplyToolGroups(IReadOnlyList<ToolDefinition> tools)
    {
        var sent = new List<ToolDefinition>(tools.Count);
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            if (ToolGroups.Of(tool.Name) is not { } group)
            {
                sent.Add(tool);
                continue;
            }

            present.Add(group.Id);
            if (_toolGroups.IsSent(group.Id) || (!LoadsToolGroups && _toolGroups.ModeOf(group.Id) != ToolGroupMode.Off))
                sent.Add(tool);
        }

        // Named even once loaded, so the list the provider has cached doesn't change more than it has to.
        var loadable = ToolGroups.All
            .Where(g => present.Contains(g.Id) && _toolGroups.ModeOf(g.Id) != ToolGroupMode.On)
            .ToList();
        if (LoadsToolGroups && loadable.Count > 0)
            sent.Add(ToolGroups.Loader(loadable, _toolGroups));
        return sent;
    }

    /// <summary>The group that keeps a call from running, or null. The loader is answered here too.</summary>
    private ToolGroup? OffGroupOf(string toolName) =>
        ToolGroups.Of(toolName) is { } group && _toolGroups.ModeOf(group.Id) == ToolGroupMode.Off ? group : null;

    private static string OffMessage(ToolGroup group) =>
        $"The {group.Name} tools are off for this chat, so they can't be used. Tell the person what you need them for; they are offered a button to turn them on.";

    /// <summary>Loads the group the model asked for, and says what happened.</summary>
    private (string Output, bool IsError, ToolGroup? Needed) LoadToolGroup(ToolCall call)
    {
        if (ToolGroups.Requested(call.Input) is not { } group)
            return ($"There is no such group. The groups are: {string.Join(", ", ToolGroups.All.Select(g => g.Id))}.", true, null);
        if (_toolGroups.ModeOf(group.Id) == ToolGroupMode.Off)
            return (OffMessage(group), false, group);

        var count = _toolRegistry.GetDefinitions().Count(t => group.Tools.Contains(t.Name));
        if (count == 0)
            return ($"No {group.Name} tools are available here.", true, null);
        _toolGroups.Load(group.Id);
        return ($"Loaded the {group.Name} tools ({count}). They stay available in this chat.", false, null);
    }
}
