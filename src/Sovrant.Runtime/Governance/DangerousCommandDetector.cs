namespace Sovrant.Runtime.Governance;

/// <summary>
/// Detects dangerous shell commands that should be blocked or warned about.
/// Includes a set of built-in patterns plus user-configured blocked commands. Each pattern is
/// matched against the text as written and against every command it would run, so extra spaces,
/// quotes, chains and wrappers do not hide one.
/// </summary>
internal sealed class DangerousCommandDetector
{
    private static readonly string[] BuiltInPatterns =
    [
        "rm -rf /",
        "rm -rf /*",
        "rm -rf ~",
        "rm -rf .",
        "git push --force main",
        "git push --force master",
        "git push -f main",
        "git push -f master",
        "git reset --hard",
        "DROP TABLE",
        "DROP DATABASE",
        "TRUNCATE TABLE",
        "chmod 777",
        "chmod -R 777",
        "mkfs.",
        "dd if=/dev/zero",
        ForkBomb,
        "shutdown",
        "reboot",
        "halt",
        "poweroff",
    ];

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

    private const string ForkBomb = ":(){:|:&};:";

    private readonly List<string> _patterns;
    private readonly List<string> _extraPatterns = [];

    internal DangerousCommandDetector(IEnumerable<string>? extraPatterns = null)
    {
        _patterns = [.. BuiltInPatterns];
        if (extraPatterns is not null)
        {
            foreach (var p in extraPatterns)
            {
                if (string.IsNullOrWhiteSpace(p))
                    continue;
                _extraPatterns.Add(p);
                if (!_patterns.Contains(p, StringComparer.OrdinalIgnoreCase))
                    _patterns.Add(p);
            }
        }
    }

    /// <summary>Returns the matched dangerous pattern, or null if the command is safe.</summary>
    internal string? Check(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;

        // The text as written is always checked, so nothing the parser misreads is let through.
        return Match(command)
            ?? ShellCommandParser.Parse(command).SelectMany(NormalForms).Select(Match).FirstOrDefault(m => m is not null)
            ?? CheckRuns(command);
    }

    /// <summary>
    /// Returns what is dangerous about a command that would really be run, or null. Stricter than
    /// <see cref="Check"/>: the program, subcommand and flags must match, so naming a pattern
    /// (<c>grep shutdown log.txt</c>) or removing one directory (<c>rm -rf ./build</c>) does not
    /// count. Commands an admin added to the blocked list always count.
    /// </summary>
    internal string? CheckRuns(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;
        if (command.Contains(ForkBomb, StringComparison.Ordinal))
            return ForkBomb;

        var commands = ShellCommandParser.Parse(command);
        return commands.Select(FindDangerousRun).FirstOrDefault(m => m is not null)
            ?? FindWindowsDelete(command)
            ?? commands.SelectMany(NormalForms).Prepend(command)
                .Select(text => _extraPatterns.Find(p => text.Contains(p, StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(m => m is not null);
    }

    private static string? FindDangerousRun(IReadOnlyList<string> words)
    {
        var program = words[0].ToUpperInvariant();
        var (_, operands) = SplitArguments(words.Skip(1));
        switch (program)
        {
            case "RM" when NormalizeRemove(words).FirstOrDefault(IsRemoveEverything) is { } everything:
                return everything;
            case var _ when DeletePrograms.Contains(program):
                return FindSystemFolderDelete(words);
            case "GIT":
                return NormalizeGit(words).FirstOrDefault();
            case "CHMOD" when operands is ["777" or "0777", ..]:
                return "chmod 777";
            case "DD" when operands.Contains("if=/dev/zero", StringComparer.Ordinal):
                return "dd if=/dev/zero";
            case "SHUTDOWN" or "REBOOT" or "HALT" or "POWEROFF":
                return words[0];
            case "SYSTEMCTL" when operands is ["reboot" or "halt" or "poweroff", ..]:
                return operands[0];
            case var _ when program.StartsWith("MKFS.", StringComparison.Ordinal):
                return words[0];
            case var _ when SqlClients.Contains(program):
                var text = NormalForms(words).First();
                return SqlPatterns.FirstOrDefault(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
            default:
                return null;
        }
    }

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

    /// <summary>Returns the first pattern found in <paramref name="text"/> exactly as written.</summary>
    internal string? Match(string text) =>
        _patterns.Find(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));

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
            .Where(o => o.StartsWith('/') || o.StartsWith('~') || o is "." or "./" or "./*" or "..")
            .Select(o => $"rm -rf {o}");
    }

    private static IEnumerable<string> NormalizeGit(IReadOnlyList<string> words)
    {
        var index = 1;
        while (index < words.Count && words[index].StartsWith('-'))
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
                    .Where(o => force || o.StartsWith('+'))
                    .Select(o => o.TrimStart('+'))
                    .Select(o => o[(o.LastIndexOf(':') + 1)..])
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
