using System.Collections.Frozen;
using System.Diagnostics;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;

namespace Sovrant.Rendering;

/// <summary>What a piece of code is. Each app has one colour for each, from docs/design (<c>--k-*</c>).</summary>
public enum CodeKind
{
    Plain,
    Keyword,
    Text,
    Name,
    Number,
    Comment,
}

/// <summary>A piece of code in one colour. It may hold line breaks.</summary>
public readonly record struct CodePiece(string Text, CodeKind Kind);

/// <summary>
/// Splits code into coloured pieces with the TextMate grammars, so that both apps colour the same code the same
/// way. Code in an unknown language, or too long to colour quickly, comes back as one plain piece.
/// </summary>
public static class CodeColors
{
    private const int MaxLength = 60_000;
    private const int MaxLineLength = 2_000;
    private static readonly TimeSpan s_maxTime = TimeSpan.FromMilliseconds(250);

    // A grammar builds its rules the first time they are needed, which can take longer than the colouring itself.
    private static readonly TimeSpan s_firstMaxTime = TimeSpan.FromSeconds(2);
    private static readonly HashSet<string> s_used = [];

    private static readonly RegistryOptions s_options = new(ThemeName.DarkPlus);
    private static readonly Registry s_registry = new(s_options);
    private static readonly FrozenDictionary<string, string> s_scopes = FindScopes();

    // A grammar builds its rules while it reads, so only one thread may use it at a time.
    private static readonly Lock s_lock = new();

    /// <param name="code">The code to colour.</param>
    /// <param name="language">The word after the opening fence, such as <c>csharp</c>, <c>c#</c> or <c>cs</c>.</param>
    public static IReadOnlyList<CodePiece> Split(string code, string? language)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (code.Length == 0) return [];
        if (code.Length > MaxLength || language is null || !s_scopes.TryGetValue(language, out var scope))
            return [new CodePiece(code, CodeKind.Plain)];

        lock (s_lock)
        {
            if (s_registry.LoadGrammar(scope) is not { } grammar) return [new CodePiece(code, CodeKind.Plain)];
            return Split(code, grammar, s_used.Add(scope) ? s_firstMaxTime : s_maxTime);
        }
    }

    private static List<CodePiece> Split(string code, IGrammar grammar, TimeSpan maxTime)
    {
        var pieces = new List<CodePiece>();
        var started = Stopwatch.GetTimestamp();
        IStateStack? state = null;
        var position = 0;
        while (position < code.Length)
        {
            var newLine = code.IndexOf('\n', position, StringComparison.Ordinal);
            var end = newLine < 0 ? code.Length : newLine;
            var line = code[position..end];
            var left = maxTime - Stopwatch.GetElapsedTime(started);
            if (line.Length > MaxLineLength || left <= TimeSpan.Zero)
            {
                Add(pieces, code[position..], CodeKind.Plain);
                break;
            }

            var result = grammar.TokenizeLine(line, state, left);
            state = result.RuleStack;
            var done = 0;
            foreach (var token in result.Tokens)
            {
                var tokenEnd = Math.Min(token.EndIndex, line.Length);
                if (tokenEnd <= done) continue;
                var text = line[done..tokenEnd];
                Add(pieces, text, KindOf(token.Scopes, text));
                done = tokenEnd;
            }
            if (done < line.Length) Add(pieces, line[done..], CodeKind.Plain);
            if (newLine >= 0) Add(pieces, "\n", CodeKind.Plain);
            position = end + 1;
        }
        return pieces;
    }

    private static void Add(List<CodePiece> pieces, string text, CodeKind kind)
    {
        // White space has no colour, so it joins what is before it.
        if (pieces.Count > 0 && (pieces[^1].Kind == kind || string.IsNullOrWhiteSpace(text)))
            pieces[^1] = pieces[^1] with { Text = pieces[^1].Text + text };
        else
            pieces.Add(new CodePiece(text, kind));
    }

    /// <summary>The innermost scope with a colour of its own decides.</summary>
    private static CodeKind KindOf(List<string> scopes, string text)
    {
        for (var i = scopes.Count - 1; i >= 0; i--)
        {
            var scope = scopes[i];
            if (Is(scope, "comment")) return CodeKind.Comment;
            if (Is(scope, "keyword.operator") && !text.Any(char.IsLetter)) return CodeKind.Plain;
            if (Is(scope, "keyword") || Is(scope, "storage") || Is(scope, "constant.language")
                || Is(scope, "support.type.primitive") || Is(scope, "markup.deleted"))
                return CodeKind.Keyword;
            if (Is(scope, "support.type.property-name") || Is(scope, "entity.name.function") || Is(scope, "entity.name.tag")
                || Is(scope, "entity.name.type") || Is(scope, "support.function") || Is(scope, "entity.other.attribute-name"))
                return CodeKind.Name;
            if (Is(scope, "constant.numeric")) return CodeKind.Number;
            if (Is(scope, "string") || Is(scope, "constant.character") || Is(scope, "markup.inserted")) return CodeKind.Text;
            if (Is(scope, "variable") || Is(scope, "meta.template.expression") || Is(scope, "meta.interpolation"))
                return CodeKind.Plain;
        }
        return CodeKind.Plain;
    }

    private static bool Is(string scope, string name) =>
        scope.StartsWith(name, StringComparison.Ordinal) && (scope.Length == name.Length || scope[name.Length] == '.');

    private static FrozenDictionary<string, string> FindScopes()
    {
        var scopes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var languages = s_options.GetAvailableLanguages();
        // Exact ids win over aliases, and aliases over file extensions such as "cs" and "yml".
        foreach (var language in languages) AddName(language.Id, language.Id);
        foreach (var language in languages)
            foreach (var alias in language.Aliases ?? []) AddName(alias, language.Id);
        foreach (var language in languages)
            foreach (var extension in language.Extensions ?? []) AddName(extension.TrimStart('.'), language.Id);
        AddName("shell", "shellscript");
        AddName("console", "shellscript");
        AddName("golang", "go");
        AddName("xaml", "xml");
        AddName("axaml", "xml");
        // Their grammars mark ordinary prose, not code.
        scopes.Remove("txt");
        scopes.Remove("log");
        return scopes.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

        void AddName(string name, string id)
        {
            if (!scopes.ContainsKey(name) && s_options.GetScopeByLanguageId(id) is { Length: > 0 } scope)
                scopes.Add(name, scope);
        }
    }
}
