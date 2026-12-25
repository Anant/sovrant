using System.Globalization;
using System.Text;

namespace Sovrant.Rendering.Charts;

public enum ChartKind
{
    /// <summary>Headline figures on their own.</summary>
    Figures,
    Columns,
    Lines,
}

/// <summary>A headline number above a chart, as the model wrote it.</summary>
public sealed record ChartFigure(string Label, string Value);

public sealed record ChartSeries(string Name, IReadOnlyList<double> Values);

/// <summary>
/// A chart in a reply (Phase 150), already checked: each app only has to draw it. When <see cref="Problem"/> is set
/// there is no picture and the numbers are shown as a table.
/// </summary>
public sealed record ReplyChart
{
    public required ChartKind Kind { get; init; }

    public required string Title { get; init; }

    public IReadOnlyList<string> Labels { get; init; } = [];

    public IReadOnlyList<ChartSeries> Series { get; init; } = [];

    public IReadOnlyList<ChartFigure> Figures { get; init; } = [];

    public string Unit { get; init; } = string.Empty;

    /// <summary>One sentence saying why the numbers are a table and not a chart; null when the chart is drawn.</summary>
    public string? Problem { get; init; }

    public bool IsDrawn => Kind != ChartKind.Figures && Problem is null;

    /// <summary>One cell of the table: the number with its unit, or a dash where a series has none.</summary>
    public string Cell(int series, int label) =>
        label < Series[series].Values.Count ? Format(Series[series].Values[label]) : "–";

    public string Format(double value)
    {
        var number = Math.Abs(value).ToString("#,0.##", CultureInfo.InvariantCulture);
        var sign = value < 0 ? "-" : string.Empty;
        return Unit switch
        {
            "" => sign + number,
            "$" or "€" or "£" or "¥" => sign + Unit + number,
            "%" => sign + number + Unit,
            _ => sign + number + " " + Unit,
        };
    }

    /// <summary>The value at an axis mark, short enough to fit beside the chart.</summary>
    public string AxisLabel(double value)
    {
        var (shortened, suffix) = Math.Abs(value) switch
        {
            >= 1_000_000_000 => (value / 1_000_000_000, "B"),
            >= 1_000_000 => (value / 1_000_000, "M"),
            >= 1_000 => (value / 1_000, "K"),
            _ => (value, string.Empty),
        };
        var number = Math.Abs(shortened).ToString("0.##", CultureInfo.InvariantCulture) + suffix;
        var sign = value < 0 ? "-" : string.Empty;
        return Unit switch
        {
            "$" or "€" or "£" or "¥" => sign + Unit + number,
            "%" => sign + number + Unit,
            _ => sign + number,
        };
    }

    /// <summary>The chart in words, for a screen reader.</summary>
    public string Description =>
        $"{Title}. {(Kind == ChartKind.Lines ? "Line" : "Column")} chart of {string.Join(" and ", Series.Select(s => s.Name))}, "
        + $"{Labels[0]} to {Labels[^1]}. Show table lists every value.";

    /// <summary>What <em>Copy data</em> puts on the clipboard: tab separated, so that it pastes into a spreadsheet.</summary>
    public string ToTabText()
    {
        var text = new StringBuilder();
        foreach (var figure in Figures)
            text.Append(Clean(figure.Label)).Append('\t').Append(Clean(figure.Value)).Append('\n');
        if (Series.Count == 0) return text.ToString();

        if (Figures.Count > 0) text.Append('\n');
        foreach (var series in Series) text.Append('\t').Append(Clean(series.Name));
        text.Append('\n');
        for (var label = 0; label < Labels.Count; label++)
        {
            text.Append(Clean(Labels[label]));
            foreach (var series in Series)
            {
                text.Append('\t');
                if (label < series.Values.Count) text.Append(series.Values[label].ToString("R", CultureInfo.InvariantCulture));
            }
            text.Append('\n');
        }
        return text.ToString();
    }

    // A model wrote these words: a spreadsheet must read them as words, never as a formula.
    private static string Clean(string cell)
    {
        var plain = cell.ReplaceLineEndings(" ").Replace('\t', ' ');
        return plain.Length > 0 && plain[0] is '=' or '+' or '-' or '@' && !double.TryParse(plain.TrimEnd('%'), CultureInfo.InvariantCulture, out _)
            ? "'" + plain
            : plain;
    }
}
