using System.Text.Json;
using Sovrant.Api.Types;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Skills;
using Sovrant.Tools.Library;

namespace Sovrant.Tools.Skills;

/// <summary>Saves a skill for the person who is asking. It is theirs alone until they share it.</summary>
public sealed class SkillCreateTool(ISkillService skills, ILibraryService library, ISessionStore? sessions = null) : ITool
{
    private static readonly ToolDefinition s_definition = new("SkillCreate", CreateSchema())
    {
        Description =
            "Saves a new skill for the person: instructions to reuse later. " +
            "It can be used by them only, until they share it on the Skills page.",
    };

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var name = input.GetStringProp("name");
        var trigger = input.GetStringProp("trigger");
        if (await LibraryToolChat.GetAsync(library, sessions, ct).ConfigureAwait(false) is not { } chat
            || await library.ViewerAsync(chat.UserId, chat.WorkspaceId, ct).ConfigureAwait(false) is not { } viewer)
        {
            return "Error: skills aren't available here.";
        }

        try
        {
            var markdown = SkillMarkdown.Checked(name, input.GetStringProp("description"), trigger, input.GetStringProp("body"));
            var file = new SkillFile("SKILL.md", System.Text.Encoding.UTF8.GetBytes(markdown.ToText()), false);
            var skill = await skills.AddAsync(viewer, LibraryAudience.JustMe, new SkillPackage(markdown, [file], []),
                SkillSourceKind.Written, ct: ct).ConfigureAwait(false);
            return $"Saved the skill '{skill.Name}' ({skill.Command}), for you only.";
        }
        catch (SkillException ex)
        {
            return "Error: " + ex.Message;
        }
    }

    private static JsonElement CreateSchema() => JsonElement.Parse("""
        {
            "type": "object",
            "properties": {
                "name":        {"type": "string", "description": "Lowercase letters, digits and hyphens (e.g. 'release-notes')."},
                "description": {"type": "string", "description": "What it does and when to use it."},
                "trigger":     {"type": "string", "description": "Command in chat (e.g. '/release-notes')."},
                "body":        {"type": "string", "description": "The instructions, in Markdown."}
            },
            "required": ["name", "description", "body"]
        }
        """);
}
