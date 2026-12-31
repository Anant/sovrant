using System.Text;

namespace Sovrant.Runtime.Governance;

/// <summary>
/// Splits a shell command line into the simple commands it would run, looking inside quotes,
/// chains, substitutions and wrappers such as <c>sh -c</c>, <c>env</c> and <c>timeout</c>.
/// Best effort: it never expands variables or runs anything, so it is a guardrail and not a sandbox.
/// </summary>
internal static class ShellCommandParser
{
    // Nested scripts can be reached both directly and through the word that holds them, so work
    // can double per level. The cap keeps a hostile input cheap to check.
    private const int MaxDepth = 6;

    /// <summary>How to skip a wrapper's own arguments to reach the command it runs.</summary>
    private sealed record Wrapper(string[] OptionsWithValue, int Operands = 0);

    private static readonly Dictionary<string, Wrapper> Wrappers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["env"] = new(["-u", "--unset", "-C", "--chdir"]),
        ["timeout"] = new(["-s", "--signal", "-k", "--kill-after"], Operands: 1),
        ["nice"] = new(["-n", "--adjustment"]),
        ["sudo"] = new(["-u", "--user", "-g", "--group", "-h", "--host", "-p", "--prompt", "-C", "-D", "-R", "-T"]),
        ["doas"] = new(["-u", "-C"]),
        ["xargs"] = new(["-I", "-n", "-P", "-L", "-s", "-d", "-E", "-a"]),
        ["nohup"] = new([]),
        ["command"] = new([]),
        ["builtin"] = new([]),
        ["exec"] = new(["-a"]),
        ["time"] = new(["-f", "-o"]),
    };

    private sealed record Found(List<IReadOnlyList<string>> Commands, ICollection<string>? RedirectTargets);

    private static readonly HashSet<string> PosixShells = new(StringComparer.OrdinalIgnoreCase)
    {
        "sh", "bash", "zsh", "dash", "ksh",
    };

    private static readonly HashSet<string> PowerShells = new(StringComparer.OrdinalIgnoreCase)
    {
        "powershell", "pwsh",
    };

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "if", "then", "elif", "else", "while", "until", "do", "!", "{", "}",
    };

    /// <summary>
    /// Returns each simple command as its words, unquoted, with variable assignments and wrappers
    /// removed. The first word is the program name without its directory.
    /// </summary>
    /// <param name="redirectTargets">Receives the files that redirections such as <c>&gt; file</c> name.</param>
    internal static IReadOnlyList<IReadOnlyList<string>> Parse(string script, ICollection<string>? redirectTargets = null)
    {
        var found = new Found([], redirectTargets);
        ParseScript(script, found, depth: 0);
        return found.Commands;
    }

    /// <summary>Whether the command only starts another one, which <see cref="Parse"/> returns on its own.</summary>
    internal static bool HoldsAnotherCommand(IReadOnlyList<string> command) =>
        Wrappers.ContainsKey(command[0])
        || string.Equals(command[0], "eval", StringComparison.OrdinalIgnoreCase)
        || ScriptFlagIndex(command) >= 0;

    private static void ParseScript(string script, Found found, int depth)
    {
        if (depth >= MaxDepth)
            return;

        foreach (var words in Tokenize(script, found, depth))
            AddCommand(words, found, depth);
    }

    private static void AddCommand(List<string> words, Found found, int depth)
    {
        var start = 0;
        while (true)
        {
            while (start < words.Count && (Keywords.Contains(words[start]) || IsAssignment(words[start])))
                start++;
            if (start >= words.Count)
                return;

            var program = ProgramName(words[start]);
            if (!Wrappers.TryGetValue(program, out var wrapper))
            {
                List<string> command = [program, .. words.Skip(start + 1)];
                found.Commands.Add(command);
                ParseInnerScript(command, found, depth);
                return;
            }

            // A wrapper is a program too, so a rule about sudo itself can match.
            found.Commands.Add([program, .. words.Skip(start + 1)]);
            start = SkipWrapperArguments(words, start + 1, wrapper, found, depth);
        }
    }

    private static int SkipWrapperArguments(
        List<string> words, int index, Wrapper wrapper, Found found, int depth)
    {
        while (index < words.Count && words[index].StartsWith('-', StringComparison.Ordinal))
        {
            var option = words[index++];
            if (option == "--")
                break;

            // env -S runs its value as a command line.
            if (option is "-S" or "--split-string" && index < words.Count)
                ParseScript(words[index], found, depth + 1);
            else if (wrapper.OptionsWithValue.Contains(option, StringComparer.Ordinal))
                index++;
        }

        return index + wrapper.Operands;
    }

    private static void ParseInnerScript(List<string> command, Found found, int depth)
    {
        var program = command[0];
        if (string.Equals(program, "eval", StringComparison.OrdinalIgnoreCase))
        {
            ParseScript(string.Join(' ', command.Skip(1)), found, depth + 1);
        }
        else if (PosixShells.Contains(program))
        {
            // Options may sit between -c and the script, so every later word is looked at.
            var flag = ScriptFlagIndex(command);
            if (flag < 0)
                return;
            foreach (var word in command.Skip(flag + 1))
                ParseScript(word, found, depth + 1);
        }
        else if (PowerShells.Contains(program) || string.Equals(program, "cmd", StringComparison.OrdinalIgnoreCase))
        {
            var flag = ScriptFlagIndex(command);
            if (flag >= 0)
                ParseScript(string.Join(' ', command.Skip(flag + 1)), found, depth + 1);
        }
    }

    /// <summary>Where the option that introduces a script is, as in <c>sh -c</c> and <c>cmd /c</c>; -1 without one.</summary>
    private static int ScriptFlagIndex(IReadOnlyList<string> command)
    {
        var isPosix = PosixShells.Contains(command[0]);
        if (!isPosix && !PowerShells.Contains(command[0]) && !string.Equals(command[0], "cmd", StringComparison.OrdinalIgnoreCase))
            return -1;

        for (var i = 1; i < command.Count; i++)
        {
            var word = command[i];
            if (isPosix
                ? word.StartsWith('-', StringComparison.Ordinal) && !word.StartsWith("--", StringComparison.Ordinal) && word.Contains('c', StringComparison.Ordinal)
                : word.ToUpperInvariant() is "-C" or "-COMMAND" or "/C" or "/K")
                return i;
        }

        return -1;
    }

    private static List<List<string>> Tokenize(string script, Found found, int depth)
    {
        var result = new List<List<string>>();
        var words = new List<string>();
        var word = new StringBuilder();
        var inWord = false;
        var isRedirectTarget = false;

        void EndWord()
        {
            if (!inWord)
                return;
            if (isRedirectTarget)
                found.RedirectTargets?.Add(word.ToString());
            else
                words.Add(word.ToString());
            word.Clear();
            inWord = false;
            isRedirectTarget = false;
        }

        void EndCommand()
        {
            EndWord();
            isRedirectTarget = false;
            if (words.Count > 0)
                result.Add(words);
            words = [];
        }

        void Append(string text)
        {
            word.Append(text);
            inWord = true;
        }

        var i = 0;
        while (i < script.Length)
        {
            var c = script[i];
            var next = i + 1 < script.Length ? script[i + 1] : '\0';
            switch (c)
            {
                case '\\' when next is '\n' or '\r':
                    i += next == '\r' && i + 2 < script.Length && script[i + 2] == '\n' ? 3 : 2;
                    break;

                case '\\' when next != '\0':
                    Append(next.ToString());
                    i += 2;
                    break;

                case '\'' when script.IndexOf('\'', i + 1, StringComparison.Ordinal) is var end and >= 0:
                    Append(script[(i + 1)..end]);
                    i = end + 1;
                    break;

                case '"' when FindClosingDoubleQuote(script, i + 1) is var end and >= 0:
                    var quoted = script[(i + 1)..end];
                    ParseSubstitutions(quoted, found, depth);
                    Append(UnescapeDoubleQuoted(quoted));
                    i = end + 1;
                    break;

                // $'...' and $"..." are quoting forms; the dollar is not part of the word.
                case '$' when next is '\'' or '"':
                    i++;
                    break;

                case '$' when next == '(':
                case '`' when script.IndexOf('`', i + 1, StringComparison.Ordinal) >= 0:
                    var close = FindSubstitutionEnd(script, i, out var contentStart);
                    ParseScript(script[contentStart..close], found, depth + 1);
                    i = Math.Min(close + 1, script.Length);
                    Append(script[(contentStart - (c == '$' ? 2 : 1))..i]);
                    break;

                case '#' when !inWord:
                    var lineEnd = script.IndexOf('\n', i, StringComparison.Ordinal);
                    i = lineEnd < 0 ? script.Length : lineEnd;
                    break;

                case '&' when next == '>':
                    EndWord();
                    i++;
                    break;

                case '<' or '>' when next != '(':
                    // In 2>file the digits name a stream; they are not an argument.
                    if (inWord && IsAllDigits(word))
                    {
                        word.Clear();
                        inWord = false;
                    }

                    EndWord();
                    while (i < script.Length && script[i] is '<' or '>' or '&' or '|')
                        i++;
                    isRedirectTarget = true;
                    break;

                case ';' or '&' or '|' or '\n' or '\r' or '(' or ')':
                    EndCommand();
                    i++;
                    break;

                case var _ when char.IsWhiteSpace(c):
                    EndWord();
                    i++;
                    break;

                default:
                    Append(c.ToString());
                    i++;
                    break;
            }
        }

        EndCommand();
        return result;
    }

    /// <summary>Parses the commands in <c>$(...)</c> and backticks, which still run inside double quotes.</summary>
    private static void ParseSubstitutions(string text, Found found, int depth)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '\\')
            {
                i += 2;
            }
            else if ((text[i] == '$' && i + 1 < text.Length && text[i + 1] == '(') ||
                     (text[i] == '`' && text.IndexOf('`', i + 1, StringComparison.Ordinal) >= 0))
            {
                var close = FindSubstitutionEnd(text, i, out var contentStart);
                ParseScript(text[contentStart..close], found, depth + 1);
                i = close + 1;
            }
            else
            {
                i++;
            }
        }
    }

    /// <summary>
    /// Finds where the substitution opening at <paramref name="start"/> closes. An unclosed one runs
    /// to the end of the text, so what follows it is still checked.
    /// </summary>
    private static int FindSubstitutionEnd(string text, int start, out int contentStart)
    {
        if (text[start] == '`')
        {
            contentStart = start + 1;
            return text.IndexOf('`', contentStart, StringComparison.Ordinal);
        }

        contentStart = start + 2;
        var open = 1;
        for (var i = contentStart; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '\\':
                    i++;
                    break;
                case '\'' when text.IndexOf('\'', i + 1, StringComparison.Ordinal) is var end and >= 0:
                    i = end;
                    break;
                case '(':
                    open++;
                    break;
                case ')' when --open == 0:
                    return i;
            }
        }

        return text.Length;
    }

    private static int FindClosingDoubleQuote(string text, int start)
    {
        var mayHoldSubstitution = true;
        for (var i = start; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (mayHoldSubstitution && text[i] == '$' && i + 1 < text.Length && text[i + 1] == '(')
            {
                // Quotes inside $(...) belong to the inner command.
                var close = FindSubstitutionEnd(text, i, out _);
                if (close < text.Length)
                    i = close;
                else
                    mayHoldSubstitution = false; // Rescanning for each unclosed one would be quadratic.
            }
            else if (text[i] == '"')
            {
                return i;
            }
        }

        return -1;
    }

    private static string UnescapeDoubleQuoted(string text)
    {
        if (!text.Contains('\\', StringComparison.Ordinal))
            return text;

        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '"' or '\\' or '$' or '`')
                i++;
            result.Append(text[i]);
        }

        return result.ToString();
    }

    private static bool IsAllDigits(StringBuilder word)
    {
        for (var i = 0; i < word.Length; i++)
        {
            if (!char.IsAsciiDigit(word[i]))
                return false;
        }

        return true;
    }

    private static bool IsAssignment(string word)
    {
        var equals = word.IndexOf('=', StringComparison.Ordinal);
        return equals > 0
            && !char.IsAsciiDigit(word[0])
            && word.AsSpan(0, equals).TrimEnd('+').IndexOfAnyExcept(AssignmentNameChars) < 0;
    }

    private static readonly System.Buffers.SearchValues<char> AssignmentNameChars =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_");

    internal static string ProgramName(string word)
    {
        var name = word[(word.LastIndexOfAny(['/', '\\']) + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        return name.Length == 0 ? word : name;
    }
}
