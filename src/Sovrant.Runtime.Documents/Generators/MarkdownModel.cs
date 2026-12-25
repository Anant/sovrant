using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Sovrant.Runtime.Documents.Generators;

/// <summary>
/// Minimal Markdown AST projection shared by the Word/PowerPoint/MigraDoc
/// generators. Markdig gives us everything we need but re-walking its tree
/// for each backend means three copies of the same inline-extraction
/// boilerplate. Instead, flatten to this neutral shape once.
/// </summary>
internal static class MarkdownModel
{
    private static readonly MarkdownPipeline s_pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .Build();

    public static IReadOnlyList<MarkdownBlock> Parse(string body)
    {
        var source = body ?? string.Empty;
        var document = Markdown.Parse(source, s_pipeline);
        var blocks = new List<MarkdownBlock>(document.Count);
        foreach (var block in document)
        {
            // Link and footnote definitions are not content of their own.
            if (block is LinkReferenceDefinitionGroup) continue;
            blocks.Add(Project(block, source));
        }
        return blocks;
    }

    private static MarkdownBlock Project(Block block, string source) => block switch
    {
        HeadingBlock h => new MarkdownBlock(MarkdownBlockKind.Heading, Math.Clamp(h.Level, 1, 6),
            ProjectInlines(h.Inline), null),
        ParagraphBlock p => new MarkdownBlock(MarkdownBlockKind.Paragraph, 0, ProjectInlines(p.Inline), null),
        CodeBlock code => new MarkdownBlock(MarkdownBlockKind.CodeBlock, 0, [], CodeText(code)),
        ListBlock list => new MarkdownBlock(MarkdownBlockKind.List, 0, [], null, ListItems: FlattenList(list, 0, source)),
        QuoteBlock quote => new MarkdownBlock(MarkdownBlockKind.Quote, 0, FlattenRuns(quote), null),
        ThematicBreakBlock => new MarkdownBlock(MarkdownBlockKind.ThematicBreak, 0, [], null),
        Table table => ProjectTable(table),
        // Anything else is shown as it was written, so nothing goes missing.
        _ => new MarkdownBlock(MarkdownBlockKind.Paragraph, 0,
            [new MarkdownRun(SourceText(block, source), false, false, false)], null),
    };

    private static string SourceText(Block block, string source) =>
        block.Span.Start >= 0 && block.Span.End < source.Length && block.Span.Length > 0
            ? source.Substring(block.Span.Start, block.Span.Length)
            : string.Empty;

    private static string CodeText(CodeBlock code) =>
        string.Join('\n', code.Lines.Lines.Take(code.Lines.Count).Select(l => l.ToString()));

    /// <summary>Every item of a list and of the lists inside it, in order, each with how deep it sits.</summary>
    private static List<MarkdownListItem> FlattenList(ListBlock list, int depth, string source)
    {
        var items = new List<MarkdownListItem>();
        foreach (var item in list.OfType<ListItemBlock>())
        {
            var runs = new List<MarkdownRun>();
            var added = false;

            void Flush()
            {
                if (added && runs.Count == 0) return;
                items.Add(new MarkdownListItem(runs, depth, list.IsOrdered));
                runs = [];
                added = true;
            }

            foreach (var child in item)
            {
                if (child is ListBlock nested)
                {
                    Flush();
                    items.AddRange(FlattenList(nested, depth + 1, source));
                    continue;
                }

                if (runs.Count > 0) runs.Add(new MarkdownRun("\n", false, false, false));
                runs.AddRange(RunsOf(child, source));
            }

            Flush();
        }
        return items;
    }

    /// <summary>The text inside a block that has to fit one paragraph (a quote, a list item).</summary>
    private static IReadOnlyList<MarkdownRun> RunsOf(Block block, string source) => block switch
    {
        LeafBlock { Inline: not null } leaf => ProjectInlines(leaf.Inline),
        CodeBlock code => [new MarkdownRun(CodeText(code), false, false, Code: true)],
        ContainerBlock container => FlattenRuns(container, source),
        _ => [new MarkdownRun(SourceText(block, source), false, false, false)],
    };

    private static List<MarkdownRun> FlattenRuns(ContainerBlock container, string source = "")
    {
        var runs = new List<MarkdownRun>();
        foreach (var inner in container)
        {
            var next = RunsOf(inner, source);
            if (next.Count == 0) continue;
            if (runs.Count > 0) runs.Add(new MarkdownRun("\n", false, false, false));
            runs.AddRange(next);
        }
        return runs;
    }

    private static MarkdownBlock ProjectTable(Table table)
    {
        var rows = table.OfType<TableRow>()
            .Select(row => new MarkdownTableRow(
                row.OfType<TableCell>().Select(cell => (IReadOnlyList<MarkdownRun>)FlattenRuns(cell)).ToList(),
                row.IsHeader))
            .ToList();
        return new MarkdownBlock(MarkdownBlockKind.Table, 0, [], null, Rows: rows);
    }

    private static IReadOnlyList<MarkdownRun> ProjectInlines(ContainerInline? inlines)
    {
        if (inlines is null) return Array.Empty<MarkdownRun>();
        var runs = new List<MarkdownRun>();
        CollectInlines(inlines, bold: false, italic: false, url: null, runs);
        return runs;
    }

    private static void CollectInlines(ContainerInline container, bool bold, bool italic, string? url, List<MarkdownRun> runs)
    {
        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline lit:
                    runs.Add(new MarkdownRun(lit.Content.ToString(), bold, italic, false, url));
                    break;
                case EmphasisInline emph:
                    var isBold = emph.DelimiterCount >= 2;
                    CollectInlines(emph, bold || isBold, italic || !isBold, url, runs);
                    break;
                case CodeInline ci:
                    runs.Add(new MarkdownRun(ci.Content, bold, italic, Code: true, url));
                    break;
                case LineBreakInline lineBreak:
                    // A wrapped source line is one paragraph; only a hard break starts a new line.
                    runs.Add(new MarkdownRun(lineBreak.IsHard ? "\n" : " ", bold, italic, false, url));
                    break;
                case LinkInline link:
                    var before = runs.Count;
                    CollectInlines(link, bold, italic, link.Url, runs);
                    if (runs.Count == before && !string.IsNullOrEmpty(link.Url))
                        runs.Add(new MarkdownRun(link.Url, bold, italic, false, link.Url));
                    break;
                case AutolinkInline auto:
                    runs.Add(new MarkdownRun(auto.Url, bold, italic, false, auto.IsEmail ? "mailto:" + auto.Url : auto.Url));
                    break;
                case HtmlEntityInline entity:
                    runs.Add(new MarkdownRun(entity.Transcoded.ToString(), bold, italic, false, url));
                    break;
                case HtmlInline html:
                    runs.Add(new MarkdownRun(html.Tag, bold, italic, false, url));
                    break;
                case TaskList task:
                    runs.Add(new MarkdownRun(task.Checked ? "\u2611" : "\u2610", bold, italic, false, url));
                    break;
                case ContainerInline other:
                    CollectInlines(other, bold, italic, url, runs);
                    break;
            }
        }
    }

    /// <summary>The address of a link that may be made clickable in a document: web and mail links only.</summary>
    public static Uri? LinkTarget(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto)
            ? uri
            : null;
}

internal enum MarkdownBlockKind
{
    Heading,
    Paragraph,
    CodeBlock,
    List,
    Quote,
    ThematicBreak,
    Table,
}

internal sealed record MarkdownBlock(
    MarkdownBlockKind Kind,
    int Level,
    IReadOnlyList<MarkdownRun> Inlines,
    string? RawText,
    IReadOnlyList<MarkdownListItem>? ListItems = null,
    IReadOnlyList<MarkdownTableRow>? Rows = null);

internal sealed record MarkdownListItem(IReadOnlyList<MarkdownRun> Runs, int Depth, bool Ordered);

internal sealed record MarkdownTableRow(IReadOnlyList<IReadOnlyList<MarkdownRun>> Cells, bool IsHeader);

internal sealed record MarkdownRun(string Text, bool Bold, bool Italic, bool Code, string? Url = null);
