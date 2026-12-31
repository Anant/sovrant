using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Sovrant.Rendering;

/// <summary>
/// Makes markdown from the model or from other people safe to show in both apps: raw HTML is escaped, links
/// with script-capable schemes are emptied, and custom <c>{...}</c> attributes are limited to harmless ones.
/// </summary>
public static class SafeMarkdown
{
    private static readonly string[] SafeAttributes = ["title", "width", "height", "alt", "align", "type", "disabled", "checked"];

    public static MarkdownPipelineBuilder MakeSafe(this MarkdownPipelineBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.DisableHtml();
        builder.DocumentProcessed += Clean;
        return builder;
    }

    /// <summary>
    /// Whether a link may be handed to the operating system: only full web and mail addresses. A relative link
    /// means nothing outside a browser, and there it could name a file on this computer.
    /// </summary>
    public static bool CanOpenOutsideBrowser(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto);

    private static void Clean(MarkdownDocument document)
    {
        foreach (var node in document.Descendants())
        {
            switch (node)
            {
                case LinkInline link when !IsSafeUrl(link.Url):
                    link.Url = string.Empty;
                    link.GetDynamicUrl = null;
                    break;
                case AutolinkInline auto when !auto.IsEmail && !IsSafeUrl(auto.Url):
                    auto.Url = string.Empty;
                    break;
            }

            node.TryGetAttributes()?.Properties?.RemoveAll(
                p => !SafeAttributes.Contains(p.Key, StringComparer.OrdinalIgnoreCase));
        }
    }

    /// <summary>Relative links and http, https and mailto, plus inline images.</summary>
    private static bool IsSafeUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return true;

        // Browsers ignore control characters and whitespace inside a scheme.
        var compact = string.Concat(url.Where(c => !char.IsControl(c) && !char.IsWhiteSpace(c)));
        var colon = compact.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0 || compact.AsSpan(0, colon).IndexOfAny('/', '?', '#') >= 0) return true;

        var scheme = compact[..colon].ToUpperInvariant();
        return scheme is "HTTP" or "HTTPS" or "MAILTO"
            || compact.StartsWith("data:image/png", StringComparison.OrdinalIgnoreCase)
            || compact.StartsWith("data:image/jpeg", StringComparison.OrdinalIgnoreCase);
    }
}
