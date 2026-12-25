using System.Globalization;
using System.Net;
using System.Text;
using Sovrant.Api.Ui;
using Sovrant.Rendering;
using Sovrant.Web.Services;

namespace Sovrant.Web.Components.Shared;

/// <summary>
/// Diagrams as HTML (Phase 152). A drawing only ever goes into an <c>img</c>, where nothing in it can run or load.
/// The buttons work through the listener in <c>interop.js</c>, because replies are plain HTML.
/// </summary>
internal static class DiagramHtml
{
    /// <summary>The card for a <c>mermaid</c> block: the drawing, or its source and why it can't be drawn.</summary>
    public static string Card(string source)
    {
        var diagram = DiagramDrawer.Draw(source);
        var drawn = diagram.Problem is null;

        var html = new StringBuilder("<div class=\"dg-card\"><div class=\"dg-card-h\">")
            .Append(SovrantIcons.Svg(IconNames.Workflow, 2))
            .Append("<span>").Append(DiagramCardText.Title).Append("</span><span class=\"dg-card-sp\"></span>");
        if (drawn) Button(html, "source", DiagramCardText.ShowSource);
        Button(html, "copy", DiagramCardText.Copy);
        if (drawn)
        {
            Button(html, "download", DiagramCardText.Download);
            Button(html, "large", DiagramCardText.OpenLarge);
        }
        html.Append("</div>");

        if (drawn) html.Append("<div class=\"dg-drawing\">").Append(Images(diagram)).Append("</div>");
        html.Append(drawn ? "<pre hidden>" : "<pre>").Append("<code>").Append(WebUtility.HtmlEncode(source)).Append("</code></pre>");

        if (!drawn)
        {
            html.Append("<div class=\"dg-card-f\"><span class=\"dg-card-fine\">").Append(WebUtility.HtmlEncode(diagram.Problem))
                .Append("</span><button type=\"button\" class=\"btn-outline btn-sm\" data-diagram=\"fix\" data-request=\"")
                .Append(WebUtility.HtmlEncode(diagram.FixRequest)).Append("\">").Append(DiagramCardText.AskForFix).Append("</button></div>");
        }
        return html.Append("</div>").ToString();
    }

    /// <summary>The drawing for each theme; the style sheet shows the one that fits.</summary>
    public static string Images(Diagram diagram)
    {
        var html = new StringBuilder();
        Image(html, "dg-light", diagram.LightSvg, diagram);
        Image(html, "dg-dark", diagram.DarkSvg, diagram);
        return html.ToString();
    }

    private static void Image(StringBuilder html, string css, string? svg, Diagram diagram)
    {
        if (svg is null) return;
        html.Append("<img class=\"").Append(css)
            .Append(CultureInfo.InvariantCulture, $"\" width=\"{Math.Ceiling(diagram.Width)}\" height=\"{Math.Ceiling(diagram.Height)}\" src=\"data:image/svg+xml;base64,")
            .Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)))
            .Append("\" alt=\"").Append(WebUtility.HtmlEncode(diagram.Description)).Append("\">");
    }

    private static void Button(StringBuilder html, string action, string label) =>
        html.Append("<button type=\"button\" class=\"btn-copy\" data-diagram=\"").Append(action).Append("\">").Append(label).Append("</button>");
}
