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
        ":(){:|:&};:",
        "shutdown",
        "reboot",
        "halt",
        "poweroff",
    ];

    private static readonly string[] GitOptionsWithValue =
        ["-C", "-c", "--git-dir", "--work-tree", "--namespace", "--exec-path"];

    private readonly List<string> _patterns;

    internal DangerousCommandDetector(IEnumerable<string>? extraPatterns = null)
    {
        _patterns = [.. BuiltInPatterns];
        if (extraPatterns is not null)
        {
            foreach (var p in extraPatterns)
            {
                if (!string.IsNullOrWhiteSpace(p) && !_patterns.Contains(p, StringComparer.OrdinalIgnoreCase))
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
            ?? ShellCommandParser.Parse(command).SelectMany(NormalForms).Select(Match).FirstOrDefault(m => m is not null);
    }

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
