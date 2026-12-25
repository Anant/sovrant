using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Rendering.Charts;

namespace Sovrant.Desktop.ViewModels;

/// <summary>A chart in a reply (Phase 150): headline figures, then the plot or the same numbers as a table.</summary>
public sealed partial class ChartCardViewModel(ReplyChart chart) : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPlot), nameof(ShowsTable), nameof(TableText))]
    private bool _asTable;

    public ReplyChart Chart { get; } = chart;

    public bool HasFigures => Chart.Figures.Count > 0;

    public bool IsDrawn => Chart.IsDrawn;

    public bool ShowsPlot => IsDrawn && !AsTable;

    public bool ShowsTable => Chart.Kind != ChartKind.Figures && !ShowsPlot;

    public bool HasProblem => Chart.Problem is not null;

    /// <summary>What the first button says.</summary>
    public string TableText => AsTable ? ChartText.ShowChart : ChartText.ShowTable;

    [RelayCommand]
    private void ToggleTable() => AsTable = !AsTable;
}
