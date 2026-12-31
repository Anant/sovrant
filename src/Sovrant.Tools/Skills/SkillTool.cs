using System.Text.Json;
using Sovrant.Api.Types;
using Sovrant.Runtime.Knowledge;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Skills;
using Sovrant.Tools.Library;

namespace Sovrant.Tools.Skills;

/// <summary>
/// Invokes a skill by name or trigger. Uses <see cref="SkillRegistry"/> for discovery
/// and <see cref="SkillRunner"/> for execution. Supports optional arguments that are
/// substituted for <c>$ARGUMENTS</c> in the skill body or appended.
/// </summary>
public sealed class SkillTool : ITool
{
    private readonly SkillRunner _runner;

    private static readonly ToolDefinition s_definition = new("Skill", CreateSchema())
    {
        Description =
            "Invokes a registered skill by name or trigger (e.g. 'tdd-workflow' or '/tdd'). " +
            "Returns the skill's workflow prompt with steps, tool constraints, and agent hints. " +
            "Use 'list' as the name to see all available skills.",
    };

    private readonly ISkillService? _skills;
    private readonly ILibraryService? _library;
    private readonly ISessionStore? _sessions;

    public SkillTool(SkillRunner runner, ISkillService? skills = null, ILibraryService? library = null, ISessionStore? sessions = null)
    {
        _runner = runner;
        _skills = skills;
        _library = library;
        _sessions = sessions;
    }

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var name = input.GetStringProp("name");
        if (string.IsNullOrWhiteSpace(name))
            return "Error: name is required.";

        var chat = _skills is null || _library is null ? null
            : await LibraryToolChat.GetAsync(_library, _sessions, ct).ConfigureAwait(false);
        if (name.Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            var mine = chat is null ? [] : await _skills!.ForChatAsync(chat, ct).ConfigureAwait(false);
            return mine.Count == 0 ? _runner.ListSkills()
                : _runner.ListSkills() + "\n## The team's skills\n" + string.Join('\n', mine.Select(s => $"- {s.Name} ({s.Command}): {s.Description}"));
        }

        if (chat is not null && await TeamSkillAsync(chat, name, input.GetStringProp("file"), ct).ConfigureAwait(false) is { } team)
            return team;

        var args = input.GetStringProp("args");
        var result = _runner.Execute(name, string.IsNullOrEmpty(args) ? null : args);

        // Phase 116 F — record attribution when the skill was found and its body returned.
        if (!result.StartsWith("Error:", StringComparison.Ordinal))
        {
            var scope = AttributionScope.Current;
            if (scope is not null)
                await scope.RecordAsync("skills", name, ct).ConfigureAwait(false);
        }

        return result;
    }

    // A team skill's instructions, or one of its files.
    private async Task<string?> TeamSkillAsync(LibraryChat chat, string name, string file, CancellationToken ct)
    {
        if (await _skills!.FindForChatAsync(chat, name, ct).ConfigureAwait(false) is not { } skill)
            return null;
        try
        {
            if (!string.IsNullOrWhiteSpace(file))
            {
                var found = await _skills.FileForChatAsync(chat, name, file, ct).ConfigureAwait(false);
                return System.Text.Encoding.UTF8.GetString(found.Content);
            }
        }
        catch (SkillException ex)
        {
            return "Error: " + ex.Message;
        }

        if (AttributionScope.Current is { } scope)
            await scope.RecordAsync("skills", skill.Name, ct).ConfigureAwait(false);
        var text = new System.Text.StringBuilder($"# Skill: {skill.Name}\n\n{skill.Instructions}\n\n");
        SkillNotes.AppendFiles(text, skill);
        return text.ToString();
    }

    private static JsonElement CreateSchema() => JsonElement.Parse("""
        {
            "type": "object",
            "properties": {
                "name": {"type": "string", "description": "Skill name or trigger (e.g. 'tdd-workflow' or '/tdd'). Use 'list' to see all available skills."},
                "args": {"type": "string", "description": "Optional arguments substituted for $ARGUMENTS in the skill template."},
                "file": {"type": "string", "description": "A file of a team skill to read, such as references/template.md."}
            },
            "required": ["name"]
        }
        """);
}
