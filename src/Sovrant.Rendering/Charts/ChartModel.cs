using OxyPlot;
using OxyPlot.Axes;
using OxyPlot.Series;

namespace Sovrant.Rendering.Charts;

/// <summary>
/// The one chart definition for both apps (OxyPlot). The legend, figures and card around it are each app's own
/// controls, so the model carries only the plot.
/// </summary>
public static class ChartModel
{
    public const double Width = 660;
    public const double Height = 230;

    /// <summary>The width of a picture for a card that is half as wide, so that its text stays readable.</summary>
    public const double HalfWidth = 400;

    private const double Left = 56, Top = 8, Right = 12, Bottom = 28;

    /// <summary>The plot's left and right edges as fractions of <see cref="Width"/>, for placing hover areas over a picture of it.</summary>
    public static double PlotStart(double width = Width) => Left / width;

    public static double PlotEnd(double width = Width) => (width - Right) / width;

    /// <summary>Series colours in their fixed order, checked for colour blindness and contrast in both themes.</summary>
    public static IReadOnlyList<string> Colors(bool dark) =>
        dark ? ["#8B73DB", "#C08022", "#2A9D8C"] : ["#6D52C6", "#C77B12", "#0B8A5F"];

    /// <summary>The colour of one series of a chart.</summary>
    public static string ColorOf(ReplyChart chart, int series, bool dark)
    {
        ArgumentNullException.ThrowIfNull(chart);
        return chart.Series[series].Tone switch
        {
            SeriesTone.Good => dark ? "#4CAF50" : "#3E9B54",
            SeriesTone.Bad => dark ? "#F44336" : "#D2453C",
            _ => Colors(dark)[series % Colors(dark).Count],
        };
    }

    /// <param name="chart">A chart with <see cref="ReplyChart.IsDrawn"/>.</param>
    public static PlotModel Build(ReplyChart chart, bool dark, string font, double width = Width)
    {
        ArgumentNullException.ThrowIfNull(chart);
        var muted = OxyColor.Parse(dark ? "#B8B8B8" : "#5A5A5A");
        var grid = OxyColor.Parse(dark ? "#3A3A3A" : "#E0E0E0");
        var model = new PlotModel
        {
            DefaultFont = font,
            DefaultFontSize = 12,
            TextColor = muted,
            Background = OxyColors.Transparent,
            PlotAreaBorderThickness = new OxyThickness(0),
            Padding = new OxyThickness(0),
            PlotMargins = new OxyThickness(Left, Top, Right, Bottom),
            IsLegendVisible = false,
        };

        var labels = new CategoryAxis
        {
            Key = "labels",
            Position = AxisPosition.Bottom,
            TickStyle = TickStyle.None,
            AxislineStyle = LineStyle.Solid,
            AxislineColor = grid,
            GapWidth = 0.6,
            IsZoomEnabled = false,
            IsPanEnabled = false,
        };
        // Long or many labels would run into each other: cut them short. The table has them in full.
        // More labels than a reply's chart may have (a long period of days): name every few and leave the rest blank.
        var every = chart.Labels.Count > ChartReader.MaxLabels ? (int)Math.Ceiling(chart.Labels.Count / 8.0) : 1;
        var room = Math.Max(3, (int)((width - Left - Right) * every / chart.Labels.Count / 7));
        for (var i = 0; i < chart.Labels.Count; i++)
        {
            var label = i % every == 0 ? chart.Labels[i] : string.Empty;
            labels.Labels.Add(label.Length > room ? label[..(room - 1)] + "…" : label);
        }
        model.Axes.Add(labels);

        var values = chart.Series.SelectMany(s => s.Values).ToList();
        var axis = new LinearAxis
        {
            Key = "values",
            Position = AxisPosition.Left,
            TickStyle = TickStyle.None,
            MajorGridlineStyle = LineStyle.Solid,
            MajorGridlineColor = grid,
            MajorGridlineThickness = 1,
            MinorTickSize = 0,
            MaximumPadding = 0.08,
            LabelFormatter = chart.AxisLabel,
            IsZoomEnabled = false,
            IsPanEnabled = false,
        };
        // The axis always includes zero, so that a column's height means its value.
        if (values.Min() >= 0) { axis.Minimum = 0; axis.MinimumPadding = 0; }
        else axis.MinimumPadding = 0.08;
        if (values.Max() <= 0) { axis.Maximum = 0; axis.MaximumPadding = 0; }
        if (values.Max() == 0 && values.Min() == 0) axis.Maximum = 1;
        model.Axes.Add(axis);

        for (var i = 0; i < chart.Series.Count; i++)
        {
            var series = chart.Series[i];
            var color = OxyColor.Parse(ColorOf(chart, i, dark));
            if (chart.Kind == ChartKind.Columns)
            {
                var bars = new BarSeries
                {
                    Title = series.Name,
                    XAxisKey = "values",
                    YAxisKey = "labels",
                    FillColor = color,
                    StrokeThickness = 0,
                };
                foreach (var value in series.Values) bars.Items.Add(new BarItem(value));
                model.Series.Add(bars);
            }
            else
            {
                var line = new LineSeries
                {
                    Title = series.Name,
                    XAxisKey = "labels",
                    YAxisKey = "values",
                    Color = color,
                    StrokeThickness = 2,
                    MarkerType = MarkerType.Circle,
                    MarkerSize = 4,
                    MarkerFill = color,
                };
                for (var k = 0; k < series.Values.Count; k++) line.Points.Add(new DataPoint(k, series.Values[k]));
                model.Series.Add(line);
            }
        }
        return model;
    }

    /// <summary>The plot as a picture, for the web.</summary>
    public static string Svg(ReplyChart chart, bool dark, double width = Width)
    {
        var model = Build(chart, dark, "Inter, Segoe UI, system-ui, sans-serif", width);
        ((IPlotModel)model).Update(updateData: true);
        using var stream = new MemoryStream();
        new OxyPlot.SvgExporter { Width = width, Height = Height, IsDocument = false }.Export(model, stream);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray()).Trim('\uFEFF', ' ', '\r', '\n');
    }
}
