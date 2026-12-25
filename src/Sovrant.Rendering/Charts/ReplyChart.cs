using System.Globalization;
using System.Text;

namespace Sovrant.Rendering.Charts;

public enum ChartKind
{
    /// <summary>Headline figures on their own.</summary>
    Figures,
    Columns,
    Lines,
    /// <summary>Rows and named columns, with no picture.</summary>
    Table,
}

/// <summary>A headline number above a chart, as the model wrote it.</summary>
public sealed record ChartFigure(string Label, string Value);

public sealed record ChartSeries(string Name, IReadOnlyList<double> Values)
{
    public SeriesTone Tone { get; init; }
}

/// <summary>A series that means success or failure keeps those colours; any other takes its place in the fixed order.</summary>
public enum SeriesTone
{
    Standard,
    Good,
    Bad,
}

/// <summary>
/// A chart or table in a reply (Phase 150), already checked: each app only has to draw it. When a chart has a
/// <see cref="Problem"/> there is no picture and the numbers are shown as a table.
/// </summary>
public sealed record ReplyChart
{
    public required ChartKind Kind { get; init; }

    public required string Title { get; init; }

    public IReadOnlyList<string> Labels { get; init; } = [];

    public IReadOnlyList<ChartSeries> Series { get; init; } = [];

    public IReadOnlyList<ChartFigure> Figures { get; init; } = [];

    public string Unit { get; init; } = string.Empty;

    /// <summary>The column names of a <see cref="ChartKind.Table"/>.</summary>
    public IReadOnlyList<string> Columns { get; init; } = [];

    /// <summary>The cells of a <see cref="ChartKind.Table"/>, one for each column in every row.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; init; } = [];

    /// <summary>The headings of the table on screen: the table's own, or a chart's series.</summary>
    public IReadOnlyList<string> Headers => Kind == ChartKind.Table ? Columns : [string.Empty, .. Series.Select(s => s.Name)];

    /// <summary>The rows of the table on screen: the table's own, or a chart's values as they are shown.</summary>
    public IReadOnlyList<IReadOnlyList<string>> TableRows => Kind == ChartKind.Table
        ? Rows
        : [.. Labels.Select((label, row) => (IReadOnlyList<string>)[label, .. Series.Select((_, i) => Cell(i, row))])];

    /// <summary>A column of numbers lines up on the right.</summary>
    public bool IsNumeric(int column) => Kind == ChartKind.Table
        ? Rows.Any(row => row[column].Length > 0) && Rows.All(row => row[column].Length == 0 || IsNumber(row[column]))
        : column > 0;

    private static bool IsNumber(string cell)
    {
        var plain = cell.Trim().TrimStart('+', '-').TrimStart('$', '€', '£', '¥').TrimEnd('%');
        return double.TryParse(plain, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _);
    }

    /// <summary>One sentence saying why the numbers are a table and not a chart; null when the chart is drawn.</summary>
    public string? Problem { get; init; }

    public bool IsDrawn => Kind is ChartKind.Columns or ChartKind.Lines && Problem is null;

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
        if (Kind == ChartKind.Table)
        {
            if (Figures.Count > 0) text.Append('\n');
            foreach (var row in Rows.Prepend(Columns)) text.AppendJoin('\t', row.Select(Clean)).Append('\n');
            return text.ToString();
        }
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
        return plain.Length > 0 && plain[0] is '=' or '+' or '-' or '@' && !IsNumber(plain)
            ? "'" + plain
            : plain;
    }
}
