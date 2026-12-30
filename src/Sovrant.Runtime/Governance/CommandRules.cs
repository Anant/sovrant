namespace Sovrant.Runtime.Governance;

/// <summary>A command rule that comes with Sovrant. Admins can switch it off but not change it.</summary>
/// <param name="Id">Stable name used in the settings.</param>
/// <param name="Name">What people see.</param>
/// <param name="Matches">A short summary of the commands it covers.</param>
public sealed record BuiltInCommandRule(string Id, string Name, string Matches);

/// <summary>What the command rules would do with a command.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CommandTestOutcome>))]
public enum CommandTestOutcome
{
    /// <summary>No rule matches. The usual approval still applies.</summary>
    NoRule,

    /// <summary>The command runs, with a warning on its result.</summary>
    Warns,

    /// <summary>A person has to approve it each time.</summary>
    Asks,

    /// <summary>The command does not run.</summary>
    Blocked,
}

/// <summary>The answer to "Test a command".</summary>
/// <param name="Command">The command that was tested.</param>
/// <param name="Outcome">What would happen.</param>
/// <param name="Reason">Why, in one sentence.</param>
public sealed record CommandTestResult(string Command, CommandTestOutcome Outcome, string Reason)
{
    /// <summary>One word for the outcome.</summary>
    public string Label => Outcome switch
    {
        CommandTestOutcome.Blocked => "Blocked",
        CommandTestOutcome.Asks => "Asks",
        CommandTestOutcome.Warns => "Warns",
        _ => "No rule",
    };
}

/// <summary>The command rules as the Governance screens show and test them.</summary>
public static class CommandRules
{
    /// <summary>The rules that come with Sovrant, in the order they are shown.</summary>
    public static IReadOnlyList<BuiltInCommandRule> BuiltIn { get; } = [.. DangerousCommandDetector.BuiltInRules.Select(r => r.Info)];

    /// <summary>Says what <paramref name="config"/> would do with a command. Runs nothing.</summary>
    public static CommandTestResult Test(GovernanceConfig config, string command)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(command);

        // The same decision the governance monitor makes, so the answer cannot drift from it.
        var match = DangerousCommandDetector.From(config).Find(command, config.Level);
        if (match is null)
            return new(command, CommandTestOutcome.NoRule, "No rule matches. The usual approval applies.");
        if (config.Level == GovernanceLevel.Minimal)
            return new(command, CommandTestOutcome.NoRule, $"{match.RuleName} matches, but rules are not applied at the Minimal level.");

        return match.Kind switch
        {
            CommandMatchKind.Ask => new(command, CommandTestOutcome.Asks, $"{match.RuleName} asks each time."),
            CommandMatchKind.Mention when config.Level != GovernanceLevel.Strict =>
                new(command, CommandTestOutcome.Warns, $"The text looks like {match.RuleName}, but the command would not do that. It runs with a warning."),
            _ => new(command, CommandTestOutcome.Blocked, match.RuleName),
        };
    }
}
