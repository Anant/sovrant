using System.Globalization;
using System.Net;
using System.Text;
using Sovrant.Rendering.Charts;

namespace Sovrant.Web.Components.Shared;

/// <summary>
/// Charts as HTML (Phase 150). The plot goes into an <c>img</c>, as diagrams do; the figures, legend, hover values and
/// table around it are the page's own. The buttons work through the listener in <c>interop.js</c>.
/// </summary>
internal static class ChartHtml
{
    /// <summary>Shown while the block is still arriving.</summary>
    public const string Arriving =
        "<div class=\"ch-card\"><div class=\"ch-h\"><span>Chart</span><span class=\"ch-sp\"></span><span class=\"code-writing\">Writing…</span></div></div>";

    /// <summary>The same, for a table.</summary>
    public const string ArrivingTable =
        "<div class=\"ch-card\"><div class=\"ch-h\"><span>Table</span><span class=\"ch-sp\"></span><span class=\"code-writing\">Writing…</span></div></div>";

    /// <summary>The card for an <c>openui</c> block, or null when it is not a chart or table and should be shown as code.</summary>
    public static string? Card(string source)
    {
        return ChartReader.Read(source) is { } chart ? Card(chart) : null;
    }

    /// <summary>The card for a chart or table that is already made.</summary>
    public static string Card(ReplyChart chart, double width = ChartModel.Width)
    {
        var html = new StringBuilder("<div class=\"ch-card\"><div class=\"ch-h\"><span>").Append(Encode(chart.Title)).Append("</span><span class=\"ch-sp\"></span>");
        if (chart.IsDrawn) Button(html, "table", ChartText.ShowTable);
        html.Append("<button type=\"button\" class=\"btn-copy\" data-chart=\"copy\" data-text=\"").Append(Encode(chart.ToTabText()))
            .Append("\">").Append(ChartText.CopyData).Append("</button></div>");

        if (chart.Figures.Count > 0)
        {
            html.Append("<div class=\"ch-stats\">");
            foreach (var figure in chart.Figures)
                html.Append("<div><b>").Append(Encode(figure.Value)).Append("</b>").Append(Encode(figure.Label)).Append("</div>");
            html.Append("</div>");
        }
        if (chart.Kind == ChartKind.Figures) return html.Append("</div>").ToString();

        if (chart.IsDrawn) Plot(html, chart, width);
        Table(html, chart);
        if (chart.Problem is { } problem) html.Append("<div class=\"ch-note\">").Append(Encode(problem)).Append("</div>");
        return html.Append("</div>").ToString();
    }

    private static void Plot(StringBuilder html, ReplyChart chart, double width)
    {
        html.Append("<div class=\"ch-body\"><div class=\"ch-legend\">");
        for (var i = 0; i < chart.Series.Count; i++)
            html.Append(CultureInfo.InvariantCulture, $"<span><i class=\"{Swatch(chart, i)}\"></i>").Append(Encode(chart.Series[i].Name)).Append("</span>");
        html.Append("</div><div class=\"ch-plot\">");
        Image(html, "dg-light", chart, width, dark: false);
        Image(html, "dg-dark", chart, width, dark: true);

        // One strip for each label, over the picture: pointing at it, or tabbing to it, shows that label's values.
        var start = ChartModel.PlotStart(width);
        var strip = (ChartModel.PlotEnd(width) - start) / chart.Labels.Count * 100;
        for (var label = 0; label < chart.Labels.Count; label++)
        {
            var left = start * 100 + label * strip;
            html.Append(CultureInfo.InvariantCulture, $"<div class=\"ch-hit{(label * 2 >= chart.Labels.Count ? " ch-hit-end" : string.Empty)}\" style=\"left:{left:0.###}%;width:{strip:0.###}%\" tabindex=\"0\">")
                .Append("<div class=\"ch-tip\"><b>").Append(Encode(chart.Labels[label])).Append("</b>");
            for (var i = 0; i < chart.Series.Count; i++)
                html.Append("<span>").Append(Encode(chart.Series[i].Name)).Append(' ').Append(Encode(chart.Cell(i, label))).Append("</span>");
            html.Append("</div></div>");
        }
        html.Append("</div></div>");
    }

    private static string Swatch(ReplyChart chart, int series) => chart.Series[series].Tone switch
    {
        SeriesTone.Good => "ch-good",
        SeriesTone.Bad => "ch-bad",
        _ => "ch-s" + (series + 1).ToString(CultureInfo.InvariantCulture),
    };

    private static void Image(StringBuilder html, string css, ReplyChart chart, double width, bool dark) =>
        html.Append("<img class=\"").Append(css)
            .Append(CultureInfo.InvariantCulture, $"\" width=\"{width}\" height=\"{ChartModel.Height}\" src=\"data:image/svg+xml;base64,")
            .Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(ChartModel.Svg(chart, dark, width))))
            .Append("\" alt=\"").Append(Encode(chart.Description)).Append("\">");

    private static void Table(StringBuilder html, ReplyChart chart)
    {
        html.Append(chart.IsDrawn ? "<div class=\"ch-table\" hidden>" : "<div class=\"ch-table\">").Append("<table><thead><tr>");
        var headers = chart.Headers;
        var numeric = new bool[headers.Count];
        for (var column = 0; column < headers.Count; column++)
        {
            numeric[column] = chart.IsNumeric(column);
            html.Append(numeric[column] ? "<th class=\"num\">" : "<th>").Append(Encode(headers[column])).Append("</th>");
        }
        html.Append("</tr></thead><tbody>");
        foreach (var row in chart.TableRows)
        {
            html.Append("<tr>");
            for (var column = 0; column < row.Count; column++)
                html.Append(numeric[column] ? "<td class=\"num\">" : "<td>").Append(Encode(row[column])).Append("</td>");
            html.Append("</tr>");
        }
        html.Append("</tbody></table></div>");
    }

    private static void Button(StringBuilder html, string action, string label) =>
        html.Append("<button type=\"button\" class=\"btn-copy\" data-chart=\"").Append(action).Append("\">").Append(label).Append("</button>");

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
