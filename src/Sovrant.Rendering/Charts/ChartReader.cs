using System.Globalization;
using OpenUI.Lang;
using OpenUI.Lang.Library;
using OpenUI.Lang.Values;

namespace Sovrant.Rendering.Charts;

/// <summary>
/// Reads an <c>openui</c> block. Only the components listed here exist, so anything else a model writes is refused and
/// shown as the text it is. Nothing is run: no queries, actions or links are part of the library.
/// </summary>
public static class ChartReader
{
    public const int MaxSeries = 3;
    public const int MaxLabels = 24;
    public const int MaxFigures = 4;
    public const int MaxColumns = 12;

    private const int MaxRows = 200;
    private const int MaxTableSeries = 12;
    private const int MaxText = 120;
    private const int MaxSource = 32_000;

    private static readonly OpenUIParser s_parser = new(Library());

    public static bool IsChart(string? language) => string.Equals(language, "openui", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a block that is still arriving, or has arrived, is a table.</summary>
    public static bool LooksLikeTable(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.AsSpan().TrimStart().StartsWith("root = Table(", StringComparison.Ordinal);
    }

    /// <summary>The chart or table, or null when the block is not one this can show.</summary>
    public static ReplyChart? Read(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > MaxSource) return null;
        try
        {
            var result = OpenUIEvaluator.Evaluate(s_parser.Parse(source));
            return result.Root is { IsUnknown: false } root ? Read(root) : null;
        }
#pragma warning disable CA1031 // whatever a model wrote, the reply must still be shown
        catch (Exception)
        {
            return null;
        }
#pragma warning restore CA1031
    }

    private static ReplyChart? Read(OuiComponent root)
    {
        var title = Text(Prop(root, "title"));
        if (title is null) return null;
        if (root.Type == "Figures")
        {
            var alone = Figures(Prop(root, "items"));
            return alone.Count == 0 ? null : new ReplyChart { Kind = ChartKind.Figures, Title = title, Figures = alone };
        }
        if (root.Type == "Table") return Table(root, title);
        if (root.Type is not ("BarChart" or "LineChart")) return null;

        if (!Prop(root, "labels").TryGetArray(out var labelValues) || labelValues.Count is 0 or > MaxRows) return null;
        var labels = new List<string>(labelValues.Count);
        foreach (var value in labelValues)
        {
            if (Text(value) is { } label) labels.Add(label);
            else return null;
        }

        if (!Prop(root, "series").TryGetArray(out var seriesValues) || seriesValues.Count is 0 or > MaxTableSeries) return null;
        var series = new List<ChartSeries>(seriesValues.Count);
        var complete = true;
        foreach (var value in seriesValues)
        {
            if (!value.TryGetComponent(out var one) || one.Type != "Series" || Text(Prop(one, "name")) is not { } name
                || !Prop(one, "values").TryGetArray(out var numbers))
                return null;
            var values = new List<double>(labels.Count);
            foreach (var item in numbers)
            {
                if (values.Count == labels.Count || !item.TryGetNumber(out var number) || !double.IsFinite(number) || Math.Abs(number) > 1e15)
                    break;
                values.Add(number);
            }
            complete &= values.Count == labels.Count && numbers.Count == labels.Count;
            series.Add(new ChartSeries(name, values));
        }
        if (series.All(s => s.Values.Count == 0)) return null;

        var problem = series.Count > MaxSeries ? ChartText.TooManySeries
            : labels.Count > MaxLabels ? ChartText.TooManyLabels
            : !complete ? ChartText.CannotDraw
            : null;
        return new ReplyChart
        {
            Kind = root.Type == "LineChart" ? ChartKind.Lines : ChartKind.Columns,
            Title = title,
            Labels = labels,
            Series = series,
            Figures = Figures(Prop(root, "figures")),
            Unit = Text(Prop(root, "unit")) is { Length: <= 8 } unit ? unit : string.Empty,
            Problem = problem,
        };
    }

    private static ReplyChart? Table(OuiComponent root, string title)
    {
        if (!Prop(root, "columns").TryGetArray(out var names) || names.Count is 0 or > MaxColumns) return null;
        var columns = new List<string>(names.Count);
        foreach (var name in names)
        {
            if (CellText(name) is { } column) columns.Add(column);
            else return null;
        }

        if (!Prop(root, "rows").TryGetArray(out var rowValues) || rowValues.Count == 0) return null;
        var rows = new List<IReadOnlyList<string>>(Math.Min(rowValues.Count, MaxRows));
        foreach (var value in rowValues.Take(MaxRows))
        {
            // A row with more cells than there are columns would lose some without saying so.
            if (!value.TryGetArray(out var cells) || cells.Count > columns.Count) return null;
            var row = new string[columns.Count];
            for (var i = 0; i < row.Length; i++)
            {
                if (i >= cells.Count) row[i] = string.Empty;
                else if (CellText(cells[i]) is { } cell) row[i] = cell;
                else return null;
            }
            rows.Add(row);
        }

        return new ReplyChart
        {
            Kind = ChartKind.Table,
            Title = title,
            Columns = columns,
            Rows = rows,
            Figures = Figures(Prop(root, "figures")),
            Problem = rowValues.Count > MaxRows ? ChartText.TooManyRows : null,
        };
    }

    // A cell may be words, a number or nothing.
    private static string? CellText(OuiValue value) =>
        value.TryGetNumber(out var number) ? number.ToString("0.##########", CultureInfo.InvariantCulture)
        : value.TryGetString(out var text) ? Text(value) ?? (string.IsNullOrWhiteSpace(text) ? string.Empty : null)
        : value.Equals(OuiValue.Null) ? string.Empty
        : null;

    private static OuiValue Prop(OuiComponent component, string name) =>
        component.TryGetProp(name, out var prop) && prop is { Value: var value } ? value : OuiValue.Null;

    private static List<ChartFigure> Figures(OuiValue value)
    {
        var figures = new List<ChartFigure>();
        if (!value.TryGetArray(out var items)) return figures;
        foreach (var item in items)
        {
            if (figures.Count == MaxFigures) break;
            if (item.TryGetComponent(out var figure) && figure.Type == "Figure"
                && Text(Prop(figure, "label")) is { } label && Text(Prop(figure, "value")) is { } shown)
                figures.Add(new ChartFigure(label, shown));
        }
        return figures;
    }

    private static string? Text(OuiValue value) =>
        value.TryGetString(out var text) && !string.IsNullOrWhiteSpace(text)
            ? (text.Length > MaxText ? text[..MaxText] + "…" : text).ReplaceLineEndings(" ")
            : null;

    private static OpenUILibrary Library()
    {
        static PropSpec Words(string name, bool required = true) => new(name, TypeShape.String, required);
        static PropSpec ListOf(string name, string component, bool required = true) =>
            new(name, new ArrayShape(new ComponentRefShape([component])), required);
        static ComponentSpec Chart(string name, string description) => new(name, description,
        [
            Words("title"),
            new PropSpec("labels", new ArrayShape(TypeShape.String), true),
            ListOf("series", "Series"),
            ListOf("figures", "Figure", required: false),
            Words("unit", required: false),
        ]);

        return OpenUILibrary.CreateBuilder("sovrant-charts")
            .Root("BarChart")
            .Add(Chart("BarChart", "Columns side by side"))
            .Add(Chart("LineChart", "Lines over an ordered axis"))
            .Add(new ComponentSpec("Table", "Rows and named columns",
            [
                Words("title"),
                // Any: a cell may be a number, which a list of words would drop without saying so.
                new PropSpec("columns", new ArrayShape(TypeShape.Any), true),
                new PropSpec("rows", new ArrayShape(new ArrayShape(TypeShape.Any)), true),
                ListOf("figures", "Figure", required: false),
            ]))
            .Add(new ComponentSpec("Series", "One named set of numbers",
                [Words("name"), new PropSpec("values", new ArrayShape(TypeShape.Number), true)]))
            .Add(new ComponentSpec("Figure", "One headline number", [Words("label"), Words("value")]))
            .Add(new ComponentSpec("Figures", "Headline numbers without a chart", [Words("title"), ListOf("items", "Figure")]))
            .Build();
    }
}
