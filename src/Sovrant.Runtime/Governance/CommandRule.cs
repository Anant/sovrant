using System.Text.Json.Serialization;

namespace Sovrant.Runtime.Governance;

/// <summary>What happens when a command matches a <see cref="CommandRule"/>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CommandRuleAction>))]
public enum CommandRuleAction
{
    /// <summary>The command does not run.</summary>
    Deny,

    /// <summary>A person has to approve the command every time, even if they allowed the tool before.</summary>
    Ask,
}

/// <summary>
/// A command rule an admin added. A command matches when it runs <see cref="Program"/> with the
/// subcommand and every flag given here; empty ones match anything.
/// </summary>
/// <param name="Program">The program's name, for example <c>npm</c>.</param>
/// <param name="Subcommand">The words that must follow it, for example <c>publish</c>.</param>
/// <param name="Flags">Flags or arguments that must all be present, separated by spaces.</param>
/// <param name="Action">Deny the command, or ask each time.</param>
/// <param name="Message">Told to the agent, so it can explain why.</param>
public sealed record CommandRule(
    [property: JsonPropertyName("program")] string Program,
    [property: JsonPropertyName("subcommand")] string Subcommand = "",
    [property: JsonPropertyName("flags")] string Flags = "",
    [property: JsonPropertyName("action")] CommandRuleAction Action = CommandRuleAction.Deny,
    [property: JsonPropertyName("message")] string Message = "")
{
    /// <summary>The command this rule matches, as a person would type it.</summary>
    [JsonIgnore]
    public string Matches => string.Join(' ', new[] { Program, Subcommand, Flags }.Where(p => !string.IsNullOrWhiteSpace(p)));

    /// <summary>Tidies what a person typed into the fields of a new rule.</summary>
    public static CommandRule Create(string? program, string? subcommand, string? flags, CommandRuleAction action, string? message) =>
        new(Tidy(program), Tidy(subcommand), Tidy(flags), action, message?.Trim() ?? string.Empty);

    /// <summary>Why this rule cannot be used, in words for the person adding it. Null when it is fine.</summary>
    public string? GetProblem()
    {
        if (string.IsNullOrWhiteSpace(Program))
            return "Enter a program, for example npm.";
        if (Words(Program).Length > 1)
            return "Enter only the program's name here, and the rest under Subcommand or Flags.";
        return null;
    }

    /// <summary>Whether this rule matches the same commands as <paramref name="other"/>.</summary>
    public bool HasSameMatchAs(CommandRule other) =>
        string.Equals(Matches, other?.Matches, StringComparison.OrdinalIgnoreCase);

    internal bool IsMatch(IReadOnlyList<string> words)
    {
        if (!string.Equals(ShellCommandParser.ProgramName(Program), words[0], StringComparison.OrdinalIgnoreCase))
            return false;

        var rest = FindAfterSubcommand(words);
        return rest >= 0 && Words(Flags).All(flag => words.Skip(1).Any(word => IsFlag(word, flag)));
    }

    /// <summary>
    /// Returns where the words after the subcommand start, or -1. Options may come first, each with
    /// a value: in <c>npm --prefix app publish</c> the subcommand is still <c>publish</c>, but in
    /// <c>npm run publish</c> it is <c>run</c>.
    /// </summary>
    private int FindAfterSubcommand(IReadOnlyList<string> words)
    {
        var subcommand = Words(Subcommand);
        if (subcommand.Length == 0)
            return 1;

        for (var i = 1; i + subcommand.Length <= words.Count; i++)
        {
            if (words.Skip(i).Take(subcommand.Length).SequenceEqual(subcommand, StringComparer.OrdinalIgnoreCase))
                return i + subcommand.Length;
            if (!words[i].StartsWith('-', StringComparison.Ordinal) && !words[i - 1].StartsWith('-', StringComparison.Ordinal))
                return -1;
        }

        return -1;
    }

    // -f is also found in a cluster such as -xf, and --target in --target=prod.
    private static bool IsFlag(string word, string flag) =>
        string.Equals(word, flag, StringComparison.Ordinal)
        || (flag.StartsWith('-', StringComparison.Ordinal) && word.StartsWith(flag + "=", StringComparison.Ordinal))
        || (flag.Length == 2 && flag[0] == '-' && word.Length > 2 && word[0] == '-' && word[1] != '-'
            && word.Contains(flag[1], StringComparison.Ordinal));

    private static string[] Words(string? text) =>
        (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static string Tidy(string? text) => string.Join(' ', Words(text));
}
