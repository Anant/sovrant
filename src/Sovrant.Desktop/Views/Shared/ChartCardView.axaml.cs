using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using OxyPlot;
using OxyPlot.Avalonia;
using Sovrant.Desktop.ViewModels;
using Sovrant.Rendering.Charts;

namespace Sovrant.Desktop.Views.Shared;

public partial class ChartCardView : UserControl
{
    private bool? _drawnDark;

    public ChartCardView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _drawnDark = null;
        Draw();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeChanged;
        Draw();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeChanged(object? sender, EventArgs e) => Draw();

    // The plot's colours are part of its model, so it is made again for the other theme.
    private void Draw()
    {
        if (DataContext is not ChartCardViewModel card) return;
        var dark = ActualThemeVariant != ThemeVariant.Light;
        if (_drawnDark == dark) return;
        _drawnDark = dark;

        var chart = card.Chart;
        Legend.Children.Clear();
        Plot.Children.Clear();
        Table.Children.Clear();
        if (chart.Kind == ChartKind.Figures) return;

        if (chart.IsDrawn) DrawPlot(chart, dark);
        DrawTable(chart);
    }

    private void DrawPlot(ReplyChart chart, bool dark)
    {
        var colors = ChartModel.Colors(dark);
        for (var i = 0; i < chart.Series.Count; i++)
        {
            var key = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 16, 0) };
            key.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = Brush.Parse(colors[i]), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            key.Children.Add(Words(chart.Series[i].Name, "TextSecondary"));
            Legend.Children.Add(key);
        }

        // Our own hover strips do the pointing, so the plot takes no input of its own.
        var controller = new PlotController();
        controller.UnbindAll();
        var plot = new PlotView
        {
            Model = ChartModel.Build(chart, dark, "fonts:Inter#Inter"),
            Controller = controller,
            Background = Brushes.Transparent,
            IsHitTestVisible = false,
        };
        AutomationProperties.SetName(plot, chart.Description);
        Plot.Children.Add(plot);

        var width = ChartModel.Width;
        var left = ChartModel.PlotStart * width;
        var right = width - ChartModel.PlotEnd * width;
        var strips = new Grid();
        strips.ColumnDefinitions.Add(new ColumnDefinition(left, GridUnitType.Pixel));
        for (var label = 0; label < chart.Labels.Count; label++)
        {
            strips.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            var values = string.Join('\n', chart.Series.Select((s, i) => $"{s.Name} {chart.Cell(i, label)}").Prepend(chart.Labels[label]));
            var strip = new Border { Focusable = true };
            strip.Classes.Add("hit");
            ToolTip.SetTip(strip, values);
            ToolTip.SetShowDelay(strip, 0);
            AutomationProperties.SetName(strip, values);
            strip.GotFocus += (_, _) => ToolTip.SetIsOpen(strip, true);
            strip.LostFocus += (_, _) => ToolTip.SetIsOpen(strip, false);
            Grid.SetColumn(strip, label + 1);
            strips.Children.Add(strip);
        }
        strips.ColumnDefinitions.Add(new ColumnDefinition(right, GridUnitType.Pixel));
        Plot.Children.Add(strips);
    }

    private void DrawTable(ReplyChart chart)
    {
        Table.RowDefinitions.Clear();
        Table.ColumnDefinitions.Clear();
        Table.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 120 });
        for (var i = 0; i < chart.Series.Count; i++)
            Table.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 110 });

        for (var row = 0; row <= chart.Labels.Count; row++)
        {
            Table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (var column = 0; column <= chart.Series.Count; column++)
            {
                var text = row == 0
                    ? column == 0 ? string.Empty : chart.Series[column - 1].Name
                    : column == 0 ? chart.Labels[row - 1] : chart.Cell(column - 1, row - 1);
                var words = Words(text, row == 0 ? "TextSecondary" : "TextPrimary");
                words.Margin = new Thickness(14, 7);
                words.HorizontalAlignment = column == 0 ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Right;
                if (row == 0) words.FontWeight = FontWeight.SemiBold;
                Grid.SetRow(words, row);
                Grid.SetColumn(words, column);
                Table.Children.Add(words);
            }
        }
    }

    private static SelectableTextBlock Words(string text, string brush)
    {
        var words = new SelectableTextBlock { Text = text, FontSize = 12.5 };
        words[!TextBlock.ForegroundProperty] = words.GetResourceObservable(brush).ToBinding();
        return words;
    }

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ChartCardViewModel card || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetValueAsync(DataFormat.Text, card.Chart.ToTabText());
        CopyButton.Content = ChartText.Copied;
        await Task.Delay(1500);
        CopyButton.Content = ChartText.CopyData;
    }
}
