using Markdig.Syntax;
using OpenUI.Lang;
using OpenUI.Lang.Library;
using Sovrant.Rendering.Charts;

namespace Sovrant.Rendering.FollowUps;

/// <summary>
/// Reads the next things a reply suggests asking (Phase 150). A suggestion is only words for the message box: the person
/// sends it or not.
/// </summary>
public static class FollowUpReader
{
    public const int MaxSuggestions = 3;
    public const int MaxLength = 80;

    private const string Start = "root = FollowUps(";
    private const int MaxSource = 4_000;

    private static readonly OpenUIParser s_parser = new(Library());

    /// <summary>True for a block that is meant to hold suggestions, whether or not it can be read.</summary>
    public static bool LooksLikeFollowUps(string source) =>
        source is not null && source.TrimStart().StartsWith(Start, StringComparison.Ordinal);

    /// <summary>True while a block has arrived too little to tell it isn't one of suggestions.</summary>
    public static bool MayBeFollowUps(string source) =>
        source is not null && (LooksLikeFollowUps(source) || Start.StartsWith(source.Trim(), StringComparison.Ordinal));

    /// <summary>The suggestions in one block; empty when it can't be read.</summary>
    public static IReadOnlyList<string> Read(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > MaxSource || !LooksLikeFollowUps(source)) return [];
        try
        {
            var root = OpenUIEvaluator.Evaluate(s_parser.Parse(source)).Root;
            if (root is not { IsUnknown: false, Type: "FollowUps" }
                || !root.TryGetProp("items", out var items) || !items.Value.TryGetArray(out var list))
            {
                return [];
            }

            var suggestions = new List<string>(MaxSuggestions);
            foreach (var entry in list)
            {
                if (suggestions.Count == MaxSuggestions) break;
                if (!entry.TryGetString(out var text)) continue;
                text = text.ReplaceLineEndings(" ").Trim();
                // One that starts like a command would run it when sent.
                if (text.Length is 0 or > MaxLength || text[0] == '/' || suggestions.Contains(text, StringComparer.Ordinal)) continue;
                suggestions.Add(text);
            }
            return suggestions;
        }
#pragma warning disable CA1031 // whatever a model wrote, the reply must still be shown
        catch (Exception)
        {
            return [];
        }
#pragma warning restore CA1031
    }

    /// <summary>The suggestions a finished reply ends with.</summary>
    public static IReadOnlyList<string> In(string reply) =>
        Blocks(reply).LastOrDefault() is { } block ? Read(ReplyMarkdown.CodeOf(block)) : [];

    /// <summary>The reply without its suggestions, for copying and exporting.</summary>
    public static string Strip(string reply)
    {
        var blocks = Blocks(reply).ToList();
        if (blocks.Count == 0) return reply;
        for (var i = blocks.Count - 1; i >= 0; i--)
        {
            var span = blocks[i].Span;
            reply = reply.Remove(span.Start, Math.Min(span.Length, reply.Length - span.Start));
        }
        return reply.TrimEnd();
    }

    private static IEnumerable<FencedCodeBlock> Blocks(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (!reply.Contains(Start, StringComparison.Ordinal)) return [];
        return ReplyMarkdown.Parse(reply, arriving: false).OfType<FencedCodeBlock>()
            .Where(code => ChartReader.IsChart(ReplyMarkdown.LanguageOf(code)) && LooksLikeFollowUps(ReplyMarkdown.CodeOf(code)));
    }

    private static OpenUILibrary Library() => OpenUILibrary.CreateBuilder("sovrant-follow-ups")
        .Root("FollowUps")
        .Add(new ComponentSpec("FollowUps", "Next things the person might ask",
            [new PropSpec("items", new ArrayShape(TypeShape.String), true)]))
        .Build();
}
