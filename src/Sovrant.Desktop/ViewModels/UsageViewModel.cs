using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Rendering.Charts;
using Sovrant.Runtime.Metrics;

namespace Sovrant.Desktop.ViewModels;

/// <summary>
/// Phase 150: the Usage tab of Home (your own) and Command Center (everyone; on Desktop the one person is the admin).
/// </summary>
public sealed partial class UsageViewModel(IUsageReports? reports, string? userId) : ViewModelBase
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Is7), nameof(Is30), nameof(Is90))]
    private int _days = 7;

    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _hasProblem;
    [ObservableProperty] private ChartCardViewModel? _figures;
    [ObservableProperty] private ChartCardViewModel? _models;

    public ObservableCollection<ChartCardViewModel> Charts { get; } = [];

    public string Scope => userId is null ? UsageCharts.Everyones : UsageCharts.Mine;

    public bool Is7 => Days == 7;

    public bool Is30 => Days == 30;

    public bool Is90 => Days == 90;

    [RelayCommand]
    private Task ShowDaysAsync(string days)
    {
        Days = int.Parse(days, System.Globalization.CultureInfo.InvariantCulture);
        return LoadAsync();
    }

    public async Task LoadAsync()
    {
        if (reports is null) return;
        var days = Days;
        try
        {
            var report = await reports.GetAsync(userId, days);
            if (days != Days) return;
            HasProblem = false;
            IsEmpty = report.IsEmpty;
            var cards = report.IsEmpty ? [] : UsageCharts.Cards(report).Select(c => new ChartCardViewModel(c)).ToList();
            Figures = cards.FirstOrDefault(c => c.Chart.Kind == ChartKind.Figures);
            Models = cards.FirstOrDefault(c => c.Chart.Kind == ChartKind.Table);
            Charts.Clear();
            foreach (var card in cards.Where(c => c.IsDrawn)) Charts.Add(card);
        }
        catch (Exception)
        {
            HasProblem = true;
        }
    }
}
