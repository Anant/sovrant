using System.Text.Json;
using Sovrant.Api.Types;

namespace Sovrant.Runtime.Tools;

/// <summary>A chat's choice for one group of tools.</summary>
public enum ToolGroupMode
{
    /// <summary>The model loads the group when the work needs it.</summary>
    Auto,

    /// <summary>Sent from the start.</summary>
    On,

    /// <summary>Never sent or run in this chat.</summary>
    Off,
}

/// <summary>A set of related tools that is sent to the model together.</summary>
/// <param name="Id">The name the model loads it by, and the one saved with a chat.</param>
/// <param name="Name">What people see.</param>
/// <param name="Summary">One line on what the group is for, for people and the model.</param>
/// <param name="Tools">The names of its tools.</param>
public sealed record ToolGroup(string Id, string Name, string Summary, IReadOnlySet<string> Tools);

/// <summary>
/// The groups of built-in tools. A tool in no group (the basic ones, and tools of integrations) is always sent.
/// </summary>
public static class ToolGroups
{
    /// <summary>The tool the model calls to load a group.</summary>
    public const string LoaderName = "LoadTools";

    public static IReadOnlyList<ToolGroup> All { get; } =
    [
        Group("documents", "Documents", "Word, PowerPoint, PDF and templates",
            "DocumentGenerate", "DocumentFromTemplate", "DocumentSuggestTemplate", "DocumentPackage",
            "DocumentListTemplates", "DocumentListPackages"),
        Group("code_building", "Code building", "New projects from code templates",
            "CodeCreate", "CodeCreateMulti", "CodeListTemplates", "CodeValidate"),
        Group("code_navigation", "Code navigation", "Definitions, references, rename",
            "LspHover", "LspDefinition", "LspReferences", "LspDiagnostics", "LspRename"),
        Group("agents", "Agents and teams", "Sub-agents, teams, swarms, workflows",
            "Agent", "Swarm", "SwarmStatus", "Workflow", "CoordinationStatus",
            "TeamCreate", "TeamRun", "TeamPublish", "TeamDelegate", "TeamStatus", "TeamDelete"),
        Group("extras", "Extras", "Background tasks, notebooks, worktrees",
            "TaskCreate", "TaskGet", "TaskList", "TaskOutput", "TaskStop", "TaskUpdate", "Sleep", "REPL", "NotebookEdit",
            "EnterWorktree", "ExitWorktree", "SkillCreate", "MCPTool", "McpAuth", "ListMcpResources", "ReadMcpResource",
            "ToolSearch"),
    ];

    private static ToolGroup Group(string id, string name, string summary, params string[] tools) =>
        new(id, name, summary, new HashSet<string>(tools, StringComparer.OrdinalIgnoreCase));

    /// <summary>What a finished call to <see cref="LoaderName"/> is listed as, or null when it loaded nothing.</summary>
    public static string? LoadedLabel(string result)
    {
        var group = All.FirstOrDefault(g => result?.StartsWith($"Loaded the {g.Name} tools", StringComparison.Ordinal) == true);
        return group is null ? null : $"Loaded {group.Name} tools";
    }

    /// <summary>The group with this id or name, or null.</summary>
    public static ToolGroup? Find(string? idOrName) =>
        All.FirstOrDefault(g => string.Equals(g.Id, idOrName, StringComparison.OrdinalIgnoreCase)
                             || string.Equals(g.Name, idOrName, StringComparison.OrdinalIgnoreCase));

    /// <summary>The group a tool belongs to, or null for a tool that is always sent.</summary>
    public static ToolGroup? Of(string toolName) => All.FirstOrDefault(g => g.Tools.Contains(toolName));

    /// <summary>The group a call to <see cref="LoaderName"/> asks for, or null.</summary>
    public static ToolGroup? Requested(JsonElement input) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty("group", out var group)
        && group.ValueKind == JsonValueKind.String
            ? Find(group.GetString())
            : null;

    /// <summary>The loader, naming the groups that can be asked for.</summary>
    public static ToolDefinition Loader(IReadOnlyList<ToolGroup> groups, ToolGroupState state)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(state);
        var lines = groups.Select(g =>
            $"- {g.Id}: {g.Summary}{(state.ModeOf(g.Id) == ToolGroupMode.Off ? " (off for this chat: calling this asks the person to turn it on)" : string.Empty)}");
        var ids = string.Join(',', groups.Select(g => $"\"{g.Id}\""));
        using var schema = JsonDocument.Parse(
            $$$"""{"type":"object","properties":{"group":{"type":"string","enum":[{{{ids}}}]}},"required":["group"]}""");
        return new ToolDefinition(LoaderName, schema.RootElement.Clone())
        {
            Description = "Loads more tools. Call this before using a tool from one of these groups, also one named elsewhere in your instructions. A loaded group stays for the rest of the chat.\n"
            + string.Join('\n', lines),
        };
    }
}

/// <summary>One chat's choices, and the groups the model has loaded in it. Saved with the chat.</summary>
public sealed class ToolGroupState
{
    private readonly Dictionary<string, ToolGroupMode> _modes = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _loaded = new(StringComparer.Ordinal);

    /// <summary>The choices that aren't Auto.</summary>
    public IReadOnlyDictionary<string, ToolGroupMode> Modes => _modes;

    public ToolGroupMode ModeOf(string groupId) => _modes.GetValueOrDefault(groupId);

    /// <summary>Whether the group's tools are sent with the next request.</summary>
    public bool IsSent(string groupId) =>
        ModeOf(groupId) == ToolGroupMode.On || (ModeOf(groupId) == ToolGroupMode.Auto && _loaded.Contains(groupId));

    /// <summary>Records that the model loaded a group.</summary>
    public void Load(string groupId) => _loaded.Add(groupId);

    /// <summary>Replaces the choices. A group that is turned off is forgotten as loaded.</summary>
    public void Choose(IReadOnlyDictionary<string, ToolGroupMode> modes)
    {
        ArgumentNullException.ThrowIfNull(modes);
        _modes.Clear();
        foreach (var (id, mode) in modes)
        {
            if (mode == ToolGroupMode.Auto) continue;
            _modes[id] = mode;
            if (mode == ToolGroupMode.Off) _loaded.Remove(id);
        }
    }

    /// <summary>
    /// Saves a person's choices with their chat, keeping what the model has loaded. A chat that isn't saved yet gets
    /// them with its first message.
    /// </summary>
    public static async Task SaveChoicesAsync(
        Session.ISessionStore store, string sessionId, string? ownerUserId,
        IReadOnlyDictionary<string, ToolGroupMode> modes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var state = Parse(await store.GetToolGroupsAsync(sessionId, ct).ConfigureAwait(false));
        state.Choose(modes);
        await store.SetToolGroupsAsync(sessionId, state.ToString(), ownerUserId, ct).ConfigureAwait(false);
    }

    /// <summary>Reads what <see cref="ToString"/> wrote. Anything it doesn't know is left out.</summary>
    public static ToolGroupState Parse(string? saved)
    {
        var state = new ToolGroupState();
        foreach (var part in (saved ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2) continue;
            if (pair[0] == "loaded")
            {
                foreach (var id in pair[1].Split(',', StringSplitOptions.RemoveEmptyEntries))
                    state._loaded.Add(id);
            }
            else if (Enum.TryParse<ToolGroupMode>(pair[1], ignoreCase: true, out var mode) && mode != ToolGroupMode.Auto)
            {
                state._modes[pair[0]] = mode;
            }
        }
        return state;
    }

    public override string ToString()
    {
        var parts = _modes.OrderBy(m => m.Key, StringComparer.Ordinal)
            .Select(m => $"{m.Key}={(m.Value == ToolGroupMode.On ? "on" : "off")}").ToList();
        if (_loaded.Count > 0)
            parts.Add("loaded=" + string.Join(',', _loaded));
        return string.Join(';', parts);
    }
}
