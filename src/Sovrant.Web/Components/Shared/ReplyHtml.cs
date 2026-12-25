using System.Net;
using System.Text;
using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Sovrant.Rendering;

namespace Sovrant.Web.Components.Shared;

/// <summary>
/// Turns one reply into HTML, one string for each top-level block, so that while a reply arrives the page only
/// replaces the block that changed. Keep one instance per reply: it remembers the code it has coloured.
/// </summary>
public sealed class ReplyHtml
{
    private Dictionary<(string Code, string? Language), string> _colored = [];
    private Dictionary<(string Code, string? Language), string> _coloredBefore = [];

    public IReadOnlyList<string> Render(string text, bool arriving)
    {
        try
        {
            var document = ReplyMarkdown.Parse(text, arriving);
            (_coloredBefore, _colored) = (_colored, []);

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

    private string Color(string code, string? language)
    {
        var key = (code, language);
        if (_colored.TryGetValue(key, out var html)) return html;
        if (!_coloredBefore.TryGetValue(key, out html))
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
            html = builder.ToString();
        }
        return _colored[key] = html;
    }

    private sealed class CodeCardRenderer(ReplyHtml reply, bool arriving) : HtmlObjectRenderer<CodeBlock>
    {
        protected override void Write(HtmlRenderer renderer, CodeBlock obj)
        {
            var language = ReplyMarkdown.LanguageOf(obj);
            renderer.EnsureLine();
            renderer.Write("<div class=\"code-block-wrapper\"><div class=\"code-block-header\"><span class=\"code-lang\">");
            renderer.Write(WebUtility.HtmlEncode(language));
            renderer.Write(ReplyMarkdown.IsBeingWritten(obj, arriving)
                ? "</span><span class=\"code-writing\">Writing…</span>"
                : "</span><button type=\"button\" class=\"btn-copy\" data-copy-code>Copy</button>");
            renderer.Write("</div><pre><code>");
            renderer.Write(reply.Color(ReplyMarkdown.CodeOf(obj), language));
            renderer.WriteLine("</code></pre></div>");
        }
    }
}
