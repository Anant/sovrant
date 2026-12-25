namespace Sovrant.Runtime.Governance;

/// <summary>How a command matched the rules.</summary>
internal enum CommandMatchKind
{
    /// <summary>The command would really run something a rule denies.</summary>
    Deny,

    /// <summary>A rule says a person must approve the command each time.</summary>
    Ask,

    /// <summary>The text looks dangerous, but the command would not do it, or not to a protected target.</summary>
    Mention,
}

/// <param name="Kind">How the command matched.</param>
/// <param name="RuleName">The rule, as people see it.</param>
/// <param name="Found">The part of the command that matched.</param>
/// <param name="IsBuiltIn">Whether the rule guards against a dangerous command, and was not added as a rule by an admin.</param>
/// <param name="Message">What an admin wants the agent to be told, if anything.</param>
internal sealed record CommandMatch(CommandMatchKind Kind, string RuleName, string Found, bool IsBuiltIn = true, string Message = "");

/// <summary>
/// Checks shell commands against the command rules: the built-in ones, the rules an admin added and
/// the admin's blocked commands. Each is matched against every command the text would run, so extra
/// spaces, quotes, chains and wrappers do not hide one. Text that only looks dangerous is reported
/// separately, as a mention.
/// </summary>
internal sealed class DangerousCommandDetector
{
    private static readonly string[] SqlPatterns = ["DROP TABLE", "DROP DATABASE", "TRUNCATE TABLE"];

    private static readonly string[] GitOptionsWithValue =
        ["-C", "-c", "--git-dir", "--work-tree", "--namespace", "--exec-path"];

    // Database patterns are SQL, so they only run when handed to one of these.
    private static readonly HashSet<string> SqlClients = new(StringComparer.OrdinalIgnoreCase)
    {
        "psql", "mysql", "mariadb", "sqlite3", "sqlcmd",
    };

    private static readonly HashSet<string> DeletePrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "rm", "rmdir", "rd", "del", "erase", "ri", "Remove-Item",
    };

    private const string ForkBombId = "fork-bomb";
    private const string ForkBomb = ":(){:|:&};:";

    /// <param name="Info">What people see.</param>
    /// <param name="Patterns">Text that counts as a mention of this rule.</param>
    /// <param name="FindRun">Returns the dangerous part of a command that would run, or null.</param>
    internal sealed record Rule(BuiltInCommandRule Info, string[] Patterns, Func<IReadOnlyList<string>, string?> FindRun);

    internal static IReadOnlyList<Rule> BuiltInRules { get; } =
    [
        new(new("delete-everything", "Delete everything", "rm -rf / · ~ · ."),
            ["rm -rf /", "rm -rf /*", "rm -rf ~", "rm -rf ."],
            words => Is(words, "rm") ? NormalizeRemove(words).FirstOrDefault(IsRemoveEverything) : null),
        new(new("delete-system-folder", "Delete a system folder", @"rm -r /etc · /usr · C:\Windows · a whole drive"),
            [],
            words => DeletePrograms.Contains(words[0]) ? FindSystemFolderDelete(words) : null),
        new(new("force-push", "Force push to main or master", "git push --force | -f main | master"),
            ["git push --force main", "git push --force master", "git push -f main", "git push -f master"],
            words => FindGit(words, "git push")),
        new(new("reset-hard", "Reset hard", "git reset --hard"),
            ["git reset --hard"],
            words => FindGit(words, "git reset")),
        new(new("drop-data", "Drop or truncate data", "DROP DATABASE · DROP TABLE · TRUNCATE TABLE"),
            SqlPatterns,
            FindSql),
        new(new("open-permissions", "Give everyone full access to files", "chmod 777"),
            ["chmod 777", "chmod -R 777"],
            words => Is(words, "chmod") && SplitArguments(words.Skip(1)).Operands is ["777" or "0777", ..] ? "chmod 777" : null),
        new(new("erase-disk", "Erase a disk", "mkfs · dd if=/dev/zero"),
            ["mkfs.", "dd if=/dev/zero"],
            words => words[0].StartsWith("mkfs.", StringComparison.OrdinalIgnoreCase) ? words[0]
                : Is(words, "dd") && words.Contains("if=/dev/zero", StringComparer.Ordinal) ? "dd if=/dev/zero" : null),
        new(new("shut-down", "Shut down the machine", "shutdown · reboot · halt · poweroff"),
            ["shutdown", "reboot", "halt", "poweroff"],
            FindShutdown),
        new(new(ForkBombId, "Fork bomb", ForkBomb), [ForkBomb], _ => null),
    ];

    private readonly List<Rule> _builtIn;
    private readonly List<CommandRule> _rules;
    private readonly List<string> _extraPatterns = [];

    internal DangerousCommandDetector(
        IEnumerable<string>? extraPatterns = null,
        IEnumerable<CommandRule>? rules = null,
        IReadOnlyCollection<string>? disabledRules = null)
    {
        _builtIn = [.. BuiltInRules.Where(r => disabledRules?.Contains(r.Info.Id, StringComparer.OrdinalIgnoreCase) != true)];
        _rules = [.. (rules ?? []).Where(r => r.GetProblem() is null)];
        _extraPatterns.AddRange((extraPatterns ?? []).Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    internal static DangerousCommandDetector From(GovernanceConfig config) =>
        new(config.BlockedCommands, config.CommandRules, config.DisabledCommandRules);

    /// <summary>
    /// Returns the match that decides what happens to a command, or null. A denied command always
    /// comes first. A mention only comes before "ask each time" at Strict, where it blocks.
    /// </summary>
    /// <param name="command">The command that would run.</param>
    /// <param name="level">The governance level.</param>
    /// <param name="toolInput">Everything the tool was given, also searched for mentions.</param>
    internal CommandMatch? Find(string command, GovernanceLevel level, string? toolInput = null)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;

        var commands = ShellCommandParser.Parse(command);
        if (FindDenied(command, commands) is { } denied)
            return denied;

        var mention = FindMention(commands.SelectMany(NormalForms).Prepend(command).Append(toolInput ?? string.Empty));
        if (mention is not null && level == GovernanceLevel.Strict)
            return mention;

        return FindRule(commands, CommandRuleAction.Ask) ?? mention;
    }

    /// <summary>Returns what is dangerous about a command or its text, or null.</summary>
    internal string? Check(string command) => Find(command, GovernanceLevel.Strict)?.Found;

    /// <summary>
    /// Returns what is denied about a command that would really be run, or null. Naming a pattern
    /// (<c>grep shutdown log.txt</c>) or removing one folder (<c>rm -rf ./build</c>) does not count.
    /// Text an admin added to the blocked commands always counts.
    /// </summary>
    internal string? CheckRuns(string command) =>
        Find(command, GovernanceLevel.Strict) is { Kind: CommandMatchKind.Deny } match ? match.Found : null;

    private CommandMatch? FindDenied(string command, IReadOnlyList<IReadOnlyList<string>> commands)
    {
        if (FindRule(commands, CommandRuleAction.Deny) is { } added)
            return added;

        foreach (var rule in _builtIn)
        {
            var found = commands.Select(rule.FindRun).FirstOrDefault(f => f is not null) ?? rule.Info.Id switch
            {
                "delete-system-folder" => FindWindowsDelete(command),
                ForkBombId when command.Contains(ForkBomb, StringComparison.Ordinal) => ForkBomb,
                _ => null,
            };
            if (found is not null)
                return new(CommandMatchKind.Deny, rule.Info.Name, found);
        }

        var blocked = commands.SelectMany(NormalForms).Prepend(command)
            .Select(text => _extraPatterns.Find(p => text.Contains(p, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(p => p is not null);
        return blocked is null ? null : new(CommandMatchKind.Deny, "Blocked commands", blocked);
    }

    private CommandMatch? FindRule(IReadOnlyList<IReadOnlyList<string>> commands, CommandRuleAction action) =>
        _rules.Find(r => r.Action == action && commands.Any(r.IsMatch)) is { } rule
            ? new(action == CommandRuleAction.Ask ? CommandMatchKind.Ask : CommandMatchKind.Deny,
                rule.Matches, rule.Matches, IsBuiltIn: false, rule.Message)
            : null;

    private CommandMatch? FindMention(IEnumerable<string> texts)
    {
        foreach (var text in texts)
        {
            foreach (var rule in _builtIn)
            {
                if (Array.Find(rule.Patterns, p => text.Contains(p, StringComparison.OrdinalIgnoreCase)) is { } pattern)
                    return new(CommandMatchKind.Mention, rule.Info.Name, pattern);
            }

            if (_extraPatterns.Find(p => text.Contains(p, StringComparison.OrdinalIgnoreCase)) is { } blocked)
                return new(CommandMatchKind.Mention, "Blocked commands", blocked);
        }

        return null;
    }

    private static bool Is(IReadOnlyList<string> words, string program) =>
        words[0].Equals(program, StringComparison.OrdinalIgnoreCase);

    private static string? FindGit(IReadOnlyList<string> words, string subcommand) =>
        Is(words, "git") ? NormalizeGit(words).FirstOrDefault(f => f.StartsWith(subcommand, StringComparison.Ordinal)) : null;

    private static string? FindSql(IReadOnlyList<string> words)
    {
        if (!SqlClients.Contains(words[0]))
            return null;
        var text = NormalForms(words).First();
        return Array.Find(SqlPatterns, p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
    }

    private static string? FindShutdown(IReadOnlyList<string> words) => words[0].ToUpperInvariant() switch
    {
        "SHUTDOWN" or "REBOOT" or "HALT" or "POWEROFF" => words[0],
        "SYSTEMCTL" when SplitArguments(words.Skip(1)).Operands is ["reboot" or "halt" or "poweroff", ..] =>
            SplitArguments(words.Skip(1)).Operands[0],
        _ => null,
    };

    /// <summary>
    /// A backslash escapes in Unix shells but separates folders in PowerShell and cmd, so a command
    /// with backslashes is read a second time with them as separators, for deletes only.
    /// </summary>
    private static string? FindWindowsDelete(string command) =>
        command.Contains('\\', StringComparison.Ordinal)
            ? ShellCommandParser.Parse(command.Replace('\\', '/'))
                .Where(words => DeletePrograms.Contains(words[0]))
                .Select(FindSystemFolderDelete)
                .FirstOrDefault(m => m is not null)
            : null;

    private static string? FindSystemFolderDelete(IReadOnlyList<string> words)
    {
        var arguments = words.Skip(1).ToList();
        if (!arguments.Exists(IsRecursiveFlag))
            return null;

        // To cmd, /q is a switch; to a Unix shell on Windows, /q would be the Q drive.
        var isCmd = arguments.Exists(a => a.Equals("/s", StringComparison.OrdinalIgnoreCase));

        // PowerShell takes several folders separated by commas.
        var target = arguments
            .Where(a => !isCmd || a.Length != 2 || a[0] != '/')
            .SelectMany(a => a.Split(',', StringSplitOptions.RemoveEmptyEntries))
            .FirstOrDefault(SystemFolders.Contains);
        return target is null ? null : $"{words[0]} {target}";
    }

    // rm -r and --recursive, PowerShell's -Recurse and its short forms, and cmd's /s.
    private static bool IsRecursiveFlag(string argument) =>
        argument.Equals("/s", StringComparison.OrdinalIgnoreCase)
        || argument.Equals("--recursive", StringComparison.Ordinal)
        || (argument.Length > 1 && argument[0] == '-' && argument[1] != '-' &&
            (argument.StartsWith("-rec", StringComparison.OrdinalIgnoreCase) ||
             argument.Skip(1).All("rRfivdI".Contains) && argument.Contains('r', StringComparison.OrdinalIgnoreCase)));

    // The root, home or current folder itself, or everything directly inside it.
    private static bool IsRemoveEverything(string normalizedRemove) =>
        normalizedRemove["rm -rf ".Length..].TrimEnd('*').TrimEnd('/') is "" or "~" or "." or ".." or "/.";

    /// <summary>
    /// Writes a command the way the patterns spell it: single spaces, and for <c>rm</c> and
    /// <c>git</c> the flags in a fixed order.
    /// </summary>
    private static IEnumerable<string> NormalForms(IReadOnlyList<string> words)
    {
        yield return string.Join(' ', words.SelectMany(
            w => w.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));

        var extra = words[0].ToUpperInvariant() switch
        {
            "RM" => NormalizeRemove(words),
            "GIT" => NormalizeGit(words),
            _ => [],
        };
        foreach (var form in extra)
            yield return form;
    }

    private static IEnumerable<string> NormalizeRemove(IReadOnlyList<string> words)
    {
        var (flags, operands) = SplitArguments(words.Skip(1));
        if (!HasFlag(flags, 'r', "--recursive") && !HasFlag(flags, 'R', "--recursive"))
            return [];
        if (!HasFlag(flags, 'f', "--force"))
            return [];

        return operands
            .Select(o => o.Replace("${HOME}", "~", StringComparison.Ordinal).Replace("$HOME", "~", StringComparison.Ordinal))
            .Where(o => o.StartsWith('/', StringComparison.Ordinal) || o.StartsWith('~', StringComparison.Ordinal) || o is "." or "./" or "./*" or "..")
            .Select(o => $"rm -rf {o}");
    }

    private static IEnumerable<string> NormalizeGit(IReadOnlyList<string> words)
    {
        var index = 1;
        while (index < words.Count && words[index].StartsWith('-', StringComparison.Ordinal))
            index += GitOptionsWithValue.Contains(words[index], StringComparer.Ordinal) ? 2 : 1;
        if (index >= words.Count)
            return [];

        var (flags, operands) = SplitArguments(words.Skip(index + 1));
        switch (words[index])
        {
            case "reset" when flags.Contains("--hard", StringComparer.Ordinal):
                return ["git reset --hard"];

            case "push":
                var force = HasFlag(flags, 'f', "--force");
                // A leading + forces that one branch; src:dst pushes to dst.
                return operands
                    .Where(o => force || o.StartsWith('+', StringComparison.Ordinal))
                    .Select(o => o.TrimStart('+'))
                    .Select(o => o[(o.LastIndexOf(':', StringComparison.Ordinal) + 1)..])
                    .Select(o => o.StartsWith("refs/heads/", StringComparison.Ordinal) ? o["refs/heads/".Length..] : o)
                    .Where(branch => branch is "main" or "master")
                    .Select(branch => $"git push --force {branch}");

            default:
                return [];
        }
    }

    private static (List<string> Flags, List<string> Operands) SplitArguments(IEnumerable<string> arguments)
    {
        List<string> flags = [], operands = [];
        var onlyOperands = false;
        foreach (var argument in arguments)
        {
            if (!onlyOperands && argument == "--")
                onlyOperands = true;
            else if (!onlyOperands && argument.Length > 1 && argument[0] == '-')
                flags.Add(argument);
            else
                operands.Add(argument);
        }

        return (flags, operands);
    }

    private static bool HasFlag(List<string> flags, char shortFlag, string longFlag) =>
        flags.Exists(f => f == longFlag ||
            (!f.StartsWith("--", StringComparison.Ordinal) && f.Contains(shortFlag, StringComparison.Ordinal)));
}
