using System.Text;
using System.Text.RegularExpressions;

namespace Sovrant.Runtime.Skills;

/// <summary>The parts of a <c>SKILL.md</c> (agentskills.io) that Sovrant reads.</summary>
public sealed partial record SkillMarkdown(string Name, string Description, string? Command, string Instructions)
{
    public const int MaxNameLength = 64;
    public const int MaxDescriptionLength = 1024;

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex NamePattern();

    [GeneratedRegex("^/[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex CommandPattern();

    /// <summary>Reads a SKILL.md, or says what is wrong with it.</summary>
    public static SkillMarkdown Parse(string text)
    {
        var lines = (text ?? string.Empty).TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        var end = lines.Length > 0 && lines[0].TrimEnd() == "---" ? Array.FindIndex(lines, 1, l => l.TrimEnd() == "---") : -1;
        if (end < 0)
            throw new SkillException("A SKILL.md starts with its name and description between two lines of ---.");

        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < end; i++)
        {
            var line = lines[i];
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || char.IsWhiteSpace(line[0]))
                continue;
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            // A value carried on indented lines, as a folded (>) or literal (|) block or a plain continuation.
            var folded = new StringBuilder(value is ">" or "|" or ">-" or "|-" ? string.Empty : value);
            while (i + 1 < end && lines[i + 1].Length > 0 && char.IsWhiteSpace(lines[i + 1][0]))
                folded.Append(folded.Length > 0 ? " " : string.Empty).Append(lines[++i].Trim());
            meta[key] = Unquote(folded.ToString());
        }

        meta.TryGetValue("name", out var name);
        meta.TryGetValue("description", out var description);
        meta.TryGetValue("trigger", out var command);
        var body = string.Join('\n', lines[(end + 1)..]).Trim();
        return Checked(name, description, command, body);
    }

    /// <summary>The same checks for a skill written in a form.</summary>
    public static SkillMarkdown Checked(string? name, string? description, string? command, string? instructions)
    {
        name = (name ?? string.Empty).Trim();
        description = (description ?? string.Empty).Trim();
        command = string.IsNullOrWhiteSpace(command) ? null : command.Trim();
        if (name.Length is 0 or > MaxNameLength || !NamePattern().IsMatch(name))
            throw new SkillException($"A skill's name is up to {MaxNameLength} lowercase letters, digits and hyphens, such as release-notes.");
        if (description.Length is 0 or > MaxDescriptionLength)
            throw new SkillException($"A skill needs a description of up to {MaxDescriptionLength} characters.");
        if (command is not null && (command.Length > MaxNameLength + 1 || !CommandPattern().IsMatch(command)))
            throw new SkillException("A command is a / followed by lowercase letters, digits and hyphens.");
        if (string.IsNullOrWhiteSpace(instructions))
            throw new SkillException("A skill needs instructions.");
        return new SkillMarkdown(name, description, command, instructions.Trim());
    }

    public string ToText() =>
        $"---\nname: {Name}\ndescription: {Quote(Description)}\n{(Command is null || Command == "/" + Name ? string.Empty : $"trigger: {Command}\n")}---\n\n{Instructions}\n";

    private static string Quote(string value) => "\"" + value.ReplaceLineEndings(" ").Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            return value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
            return value[1..^1].Replace("''", "'", StringComparison.Ordinal);
        return value;
    }
}
