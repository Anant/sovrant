using System.Net;
using System.Text;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Sovrant.Rendering;
using Sovrant.Rendering.Charts;
using Sovrant.Rendering.FollowUps;
using Sovrant.Rendering.Forms;

namespace Sovrant.Web.Components.Shared;

/// <summary>
/// Turns one reply into HTML, one string for each top-level block, so that while a reply arrives the page only
/// replaces the block that changed. Keep one instance per reply: it remembers the code it has coloured and the diagrams
/// it has drawn.
/// </summary>
public sealed class ReplyHtml
{
    /// <summary>
    /// A block that starts with this is not HTML: the rest of it is the source of a form. Markdown never produces the
    /// character, so a reply can't write one.
    /// </summary>
    public const char FormMarker = '\u0001';

    private Dictionary<(string Code, string? Language), string> _made = [];
    private Dictionary<(string Code, string? Language), string> _madeBefore = [];

    public IReadOnlyList<string> Render(string text, bool arriving)
    {
        try
        {
            var document = ReplyMarkdown.Parse(text.Replace(FormMarker.ToString(), string.Empty, StringComparison.Ordinal), arriving);
            (_madeBefore, _made) = (_made, []);

            var blocks = new List<string>(document.Count);
            foreach (var block in document)
            {
                using var writer = new StringWriter();
                var renderer = new HtmlRenderer(writer);
                ReplyMarkdown.Pipeline.Setup(renderer);
                renderer.ObjectRenderers.Replace<CodeBlockRenderer>(new CodeCardRenderer(this, arriving));
                renderer.Render(block);
                if (writer.ToString() is { Length: > 0 } html) blocks.Add(html);
            }
            return blocks;
        }
        catch (Exception)
        {
            return [$"<pre>{WebUtility.HtmlEncode(text)}</pre>"];
        }
    }

    private string Color(string code, string? language) => Remember(code, language, static (code, language) =>
    {
        var builder = new StringBuilder(code.Length * 2);
        foreach (var piece in CodeColors.Split(code, language))
        {
            var encoded = WebUtility.HtmlEncode(piece.Text);
            var name = piece.Kind switch
            {
                CodeKind.Keyword => "k",
                CodeKind.Text => "s",
                CodeKind.Name => "f",
                CodeKind.Number => "n",
                CodeKind.Comment => "c",
                _ => null,
            };
            if (name is null) builder.Append(encoded);
            else builder.Append("<span class=\"").Append(name).Append("\">").Append(encoded).Append("</span>");
        }
        return builder.ToString();
    });

    private string Remember(string code, string? language, Func<string, string?, string> make)
    {
        var key = (code, language);
        if (_made.TryGetValue(key, out var html)) return html;
        if (!_madeBefore.TryGetValue(key, out html)) html = make(code, language);
        return _made[key] = html;
    }

    private sealed class CodeCardRenderer(ReplyHtml reply, bool arriving) : HtmlObjectRenderer<CodeBlock>
    {
        protected override void Write(HtmlRenderer renderer, CodeBlock obj)
        {
            var language = ReplyMarkdown.LanguageOf(obj);
            var beingWritten = ReplyMarkdown.IsBeingWritten(obj, arriving);
            renderer.EnsureLine();
            // Suggestions are buttons under the reply, not part of its text.
            if (obj.Parent is MarkdownDocument && ChartReader.IsChart(language)
                && (beingWritten ? FollowUpReader.MayBeFollowUps(ReplyMarkdown.CodeOf(obj)) : FollowUpReader.LooksLikeFollowUps(ReplyMarkdown.CodeOf(obj))))
            {
                return;
            }
            if (DiagramDrawer.IsDiagram(language) && !beingWritten)
            {
                renderer.WriteLine(reply.Remember(ReplyMarkdown.CodeOf(obj), "\0diagram", static (source, _) => DiagramHtml.Card(source)));
                return;
            }
            if (ChartReader.IsChart(language) && FormReader.LooksLikeForm(ReplyMarkdown.CodeOf(obj)))
            {
                if (beingWritten)
                {
                    renderer.WriteLine("<div class=\"ch-card\"><div class=\"ch-h\"><span class=\"code-writing\">" + FormText.Writing + "</span></div></div>");
                    return;
                }
                // A form has fields to fill in, so the page draws it itself; only one that stands on its own can be.
                if (obj.Parent is MarkdownDocument && FormReader.Read(ReplyMarkdown.CodeOf(obj)) is not null)
                {
                    renderer.Write(FormMarker);
                    renderer.Write(ReplyMarkdown.CodeOf(obj));
                    return;
                }
            }
            else if (ChartReader.IsChart(language))
            {
                if (beingWritten)
                {
                    renderer.WriteLine(ChartReader.LooksLikeTable(ReplyMarkdown.CodeOf(obj)) ? ChartHtml.ArrivingTable : ChartHtml.Arriving);
                    return;
                }
                if (reply.Remember(ReplyMarkdown.CodeOf(obj), "\0chart", static (source, _) => ChartHtml.Card(source) ?? string.Empty) is { Length: > 0 } card)
                {
                    renderer.WriteLine(card);
                    return;
                }
            }
            renderer.Write("<div class=\"code-block-wrapper\"><div class=\"code-block-header\"><span class=\"code-lang\">");
            renderer.Write(WebUtility.HtmlEncode(language));
            renderer.Write(beingWritten
                ? "</span><span class=\"code-writing\">Writing…</span>"
                : "</span><button type=\"button\" class=\"btn-copy\" data-copy-code>Copy</button>");
            renderer.Write("</div><pre><code>");
            renderer.Write(reply.Color(ReplyMarkdown.CodeOf(obj), language));
            renderer.WriteLine("</code></pre></div>");
        }
    }
}
