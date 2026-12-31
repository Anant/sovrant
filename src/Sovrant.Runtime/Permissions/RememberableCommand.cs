using System.Text;
using Sovrant.Runtime.Governance;

namespace Sovrant.Runtime.Permissions;

/// <summary>
/// Decides which shell commands an approval may be remembered for (Phase 161, part C). It only accepts a
/// single plain command: when in doubt it says no, and the person is simply asked again.
/// </summary>
public static class RememberableCommand
{
    private const string Chained = "Commands that chain, redirect or start other commands";
    private const string Packages = "Package installs and publishes";
    private const string Network = "Commands that use the network";
    private const string Deploys = "Deploys";
    private const string Destructive = "Commands that delete or change a lot";

    // Refused even inside quotes. What is quoted differs per shell, and this check does not know which one runs it.
    private static readonly System.Buffers.SearchValues<char> ShellSyntax = System.Buffers.SearchValues.Create(";&|<>$`(){}%^");

    private static readonly Dictionary<string, string> Programs = Group(
        (Chained, "sh bash zsh dash ksh fish csh tcsh cmd powershell pwsh eval source . exec env sudo doas su xargs nohup command builtin time timeout nice watch parallel start start-process saps iex invoke-expression invoke-command icm wsl osascript"),
        (Packages, "npx bunx pnpx uvx pip pip3 pipx poetry gem apt apt-get dnf yum zypper apk pacman brew port choco winget scoop snap flatpak nuget conda mamba composer twine install-module install-package"),
        (Network, "curl wget ssh scp sftp rsync ftp tftp telnet nc ncat netcat socat ping dig nslookup gh glab aws az gcloud gsutil invoke-webrequest iwr invoke-restmethod irm start-bitstransfer"),
        (Deploys, "kubectl helm terraform tofu pulumi ansible ansible-playbook docker docker-compose podman vercel netlify fly flyctl heroku wrangler firebase serverless sls cdk sam cap"),
        (Destructive, "rm rmdir unlink shred dd mkfs format fdisk parted diskpart wipefs truncate mv chmod chown chgrp icacls takeown del erase rd ri remove-item move-item clear-content set-acl kill pkill killall stop-process taskkill shutdown reboot halt poweroff stop-computer restart-computer reg regedit systemctl service crontab schtasks"));

    // The first plain word after one of these programs says what it does.
    private static readonly Dictionary<string, Dictionary<string, string>> Subcommands = new(StringComparer.OrdinalIgnoreCase)
    {
        ["npm"] = Group((Packages, "install i ci add update up upgrade uninstall remove rm un unlink link ln exec x create init dedupe prune rebuild audit version"), (Network, "login logout adduser view info search ping token access")),
        ["pnpm"] = Group((Packages, "install i add update up upgrade uninstall remove rm un unlink link ln exec dlx create init prune rebuild import patch")),
        ["yarn"] = Group((Packages, "install add up upgrade remove unlink link dlx exec create init import global")),
        ["bun"] = Group((Packages, "install i add update remove rm link unlink x create init pm upgrade")),
        ["uv"] = Group((Packages, "pip add remove sync lock tool python self")),
        ["cargo"] = Group((Packages, "install uninstall add remove update fetch yank owner"), (Network, "login search")),
        ["go"] = Group((Packages, "install get mod")),
        ["dotnet"] = Group((Packages, "add remove restore nuget tool workload package new")),
        ["make"] = Group((Destructive, "distclean")),
    };

    // Everything else git does can use the network, lose work or run a configured program.
    private static readonly HashSet<string> SafeGit = new(StringComparer.Ordinal)
    {
        "status", "diff", "log", "show", "blame", "add", "commit", "rev-parse", "ls-files", "shortlog", "describe",
    };

    private static readonly HashSet<string> Interpreters = new(StringComparer.OrdinalIgnoreCase)
    {
        "python", "python3", "py", "node", "deno", "bun", "ruby", "perl", "php", "lua", "rscript", "julia",
    };

    // On their own these cover far more than one kind of command.
    private static readonly HashSet<string> NeedsMore = new(Interpreters, StringComparer.OrdinalIgnoreCase)
    {
        "npm", "pnpm", "yarn", "dotnet", "cargo", "go", "make", "git", "gradle", "mvn", "uv",
    };

    /// <summary>Why this command is asked about every time, in words for the person. Null when it can be remembered.</summary>
    public static string? GetProblem(string? command) =>
        GetKind(command) is { } kind ? $"{kind} are asked every time. They can't be remembered." : null;

    /// <summary>Why commands starting with this cannot always be allowed. Null when they can.</summary>
    public static string? GetPrefixProblem(string? prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix))
            return "Enter how the command starts, for example npm test.";
        if (GetKind(prefix) is { } kind)
            return $"{kind} can't always be allowed.";
        var words = Split(prefix)!;
        return words.Count == 1 && NeedsMore.Contains(Name(words[0]))
            ? $"Add what follows {words[0]} too, for example npm test."
            : null;
    }

    /// <summary>What to offer for "Always allow commands starting with", or null when nothing fits.</summary>
    internal static string? SuggestPrefix(string command)
    {
        if (Split(command) is not { Count: > 0 } words)
            return null;

        // "npm run" would cover every script, so its name belongs to the prefix.
        var count = words.Count < 2 || !IsPlain(words[1]) ? words.Count
            : words.Count > 2 && words[1] is "run" or "run-script" ? 3
            : 2;
        var prefix = string.Join(' ', words.Take(count));
        // Quoted words would not survive being written out like this.
        return GetPrefixProblem(prefix) is null && IsMatch(command, prefix) ? prefix : null;
    }

    /// <summary>Whether both are the same command, apart from spacing and quoting.</summary>
    internal static bool IsSame(string command, string remembered) =>
        Split(command) is { } a && Split(remembered) is { } b && a.SequenceEqual(b, StringComparer.Ordinal);

    /// <summary>Whether the command starts with these words. <c>npm test</c> covers <c>npm test -- --watch</c>, not <c>npm testing</c>.</summary>
    internal static bool IsMatch(string command, string prefix) =>
        Split(command) is { } words && Split(prefix) is { Count: > 0 } start
        && words.Count >= start.Count && words.Take(start.Count).SequenceEqual(start, StringComparer.Ordinal);

    private static string? GetKind(string? command)
    {
        if (Split(command) is not { Count: > 0 } words || words[0].Contains('=', StringComparison.Ordinal)
            || IsEscaped(words[0], isProgram: true) || words.Skip(1).Any(w => IsEscaped(w, isProgram: false)))
            return Chained;

        var program = Name(words[0]);
        if (Programs.TryGetValue(program, out var kind))
            return kind;
        if (program.StartsWith("mkfs", StringComparison.OrdinalIgnoreCase))
            return Destructive;

        var arguments = words.Skip(1).ToList();
        if (string.Equals(program, "git", StringComparison.OrdinalIgnoreCase))
            return arguments.Count == 0 || SafeGit.Contains(arguments[0]) ? null : "Git commands that use the network or can lose work";
        if (string.Equals(program, "yarn", StringComparison.OrdinalIgnoreCase) && arguments.TrueForAll(a => a.StartsWith('-', StringComparison.Ordinal)))
            return Packages; // "yarn" alone installs.
        if (Subcommands.TryGetValue(program, out var subcommands))
        {
            // An option can take a value, as in npm --prefix app install, so the words after it count too.
            for (var i = 0; i < arguments.Count; i++)
            {
                if (subcommands.TryGetValue(arguments[i], out kind))
                    return kind;
                if (!arguments[i].StartsWith('-', StringComparison.Ordinal) && (i == 0 || !arguments[i - 1].StartsWith('-', StringComparison.Ordinal)))
                    break;
            }
        }

        if (Interpreters.Contains(program) && arguments.Exists(RunsText))
            return Chained;
        if (string.Equals(program, "find", StringComparison.OrdinalIgnoreCase)
            && arguments.Exists(a => a is "-exec" or "-execdir" or "-ok" or "-okdir" or "-delete" || a.StartsWith("-fprint", StringComparison.Ordinal)))
            return Destructive;
        if (arguments.Exists(a => a.Contains("://", StringComparison.Ordinal)))
            return Network;

        // Scripts named after what they do: npm run deploy:prod, make publish.
        foreach (var part in arguments.Where(IsPlain).SelectMany(a => a.Split(':', '-', '_')))
        {
            switch (part.ToUpperInvariant())
            {
                case "INSTALL" or "UNINSTALL" or "PUBLISH":
                    return Packages;
                case "DEPLOY" or "UNDEPLOY":
                    return Deploys;
            }
        }

        return DangerousCommandDetector.From(new GovernanceConfig()).Find(command!, GovernanceLevel.Strict) is null ? null : Destructive;
    }

    // To a POSIX shell r\m is rm, so a backslash is only accepted where it looks like a Windows path.
    private static bool IsEscaped(string word, bool isProgram) =>
        word.Contains('\\', StringComparison.Ordinal)
        && !(word.StartsWith(@".\", StringComparison.Ordinal) || word.StartsWith(@"..\", StringComparison.Ordinal)
            || word.StartsWith(@"\\", StringComparison.Ordinal) || FolderPath.HasDrive(word)
            || (!isProgram && word.Contains('.', StringComparison.Ordinal)));

    // python -c "...", node -e "...", node --eval=..., python -m pip
    private static bool RunsText(string argument) =>
        argument == "-" || argument.StartsWith("--eval", StringComparison.Ordinal) || argument.StartsWith("--print", StringComparison.Ordinal)
        || (argument.Length > 1 && argument[0] == '-' && argument[1] != '-' && argument.AsSpan(1).IndexOfAny("cempr") >= 0);

    /// <summary>The words of one plain command, or null when it is anything more than that.</summary>
    private static List<string>? Split(string? command)
    {
        if (command is null || command.AsSpan().IndexOfAny(ShellSyntax) >= 0)
            return null;

        List<string> words = [];
        var word = new StringBuilder();
        var inWord = false;
        var quote = '\0';
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            // Line breaks end a command; other odd spaces look like a gap but may not be one to the shell.
            if (char.IsControl(c) && c != '\t' || (char.IsWhiteSpace(c) && c is not (' ' or '\t')))
                return null;

            if (quote != '\0')
            {
                if (c == '\\' && i + 1 < command.Length && command[i + 1] is '"' or '\'')
                    return null;
                if (c == quote) quote = '\0';
                else word.Append(c);
            }
            else if (c is '"' or '\'')
            {
                if (i > 0 && command[i - 1] == '\\')
                    return null;
                quote = c;
                inWord = true;
            }
            else if (c is ' ' or '\t')
            {
                if (inWord) words.Add(word.ToString());
                word.Clear();
                inWord = false;
            }
            else
            {
                word.Append(c);
                inWord = true;
            }
        }

        if (quote != '\0')
            return null;
        if (inWord) words.Add(word.ToString());
        return words;
    }

    private static string Name(string word)
    {
        var name = ShellCommandParser.ProgramName(word);
        return Path.GetExtension(name).ToUpperInvariant() is ".CMD" or ".BAT" or ".PS1" or ".COM" ? Path.GetFileNameWithoutExtension(name) : name;
    }

    private static bool IsPlain(string word) =>
        char.IsAsciiLetter(word.FirstOrDefault()) && word.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':');

    private static Dictionary<string, string> Group(params (string Kind, string Words)[] groups) =>
        groups.SelectMany(g => g.Words.Split(' ').Select(w => (w, g.Kind))).ToDictionary(p => p.w, p => p.Kind, StringComparer.OrdinalIgnoreCase);
}
