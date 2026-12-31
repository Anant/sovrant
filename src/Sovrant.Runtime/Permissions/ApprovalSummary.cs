using System.Text;
using System.Text.Json;

namespace Sovrant.Runtime.Permissions;

/// <summary>What an approval card shows for a tool's input: labelled lines a person can read, not the raw JSON.</summary>
public static class ApprovalSummary
{
    private const int MaxLines = 6;
    private const int MaxChars = 400;

    /// <summary>Ids Sovrant fills in for itself. They say nothing about what is being approved.</summary>
    private static readonly HashSet<string> InternalIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "run_id", "workspace_id", "project_id", "session_id",
    };

    /// <summary>One "Name: value" entry per input property, with long values cut short.</summary>
    public static string For(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
            return input.ValueKind == JsonValueKind.Undefined ? string.Empty : Cut(input.ToString());

        var text = new StringBuilder();
        foreach (var property in input.EnumerateObject())
        {
            if (InternalIds.Contains(property.Name) || property.Value.ValueKind == JsonValueKind.Null)
                continue;

            var value = Cut(property.Value.ToString().Trim());
            if (text.Length > 0)
                text.Append('\n');
            text.Append(Label(property.Name))
                .Append(value.Contains('\n', StringComparison.Ordinal) ? ":\n" : ": ")
                .Append(value);
        }

        return text.ToString();
    }

    private static string Label(string name)
    {
        var words = name.Replace('_', ' ');
        return words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];
    }

    private static string Cut(string value)
    {
        var lines = value.Split('\n');
        var shown = lines.Length > MaxLines ? string.Join('\n', lines.Take(MaxLines)) : value;
        if (shown.Length > MaxChars)
            shown = shown[..MaxChars];
        return shown.Length < value.Length ? shown.TrimEnd() + " …" : shown;
    }
}
