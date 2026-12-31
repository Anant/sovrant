using System.Globalization;
using Sovrant.Runtime.Metrics;

namespace Sovrant.Rendering.Charts;

/// <summary>
/// Phase 150: the Usage tab as the same cards a reply's charts use, so that both apps draw it alike: the figures first,
/// then one card for each question.
/// </summary>
public static class UsageCharts
{
    public const string Empty = "Nothing to chart yet";
    public const string EmptyHint = "Cost, tokens and runs appear here after your next chat or run.";
    public const string Mine = "Your own chats and runs.";
    public const string Everyones = "Everyone on this Sovrant. Totals only: no one's chats or files are shown.";
    public const string Footnote =
        "Costs are estimates from list prices. Runs are agent, team, swarm and workflow runs; chats are not counted as runs. " +
        "Stopped runs are left out of the success rate, and workflows out of the run time.";

    /// <summary>The periods on offer, in days.</summary>
    public static IReadOnlyList<int> Periods { get; } = [7, 30, 90];

    public static IReadOnlyList<ReplyChart> Cards(UsageReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var labels = report.Days.Select(d => d.Date.ToString("MMM d", CultureInfo.InvariantCulture)).ToList();
        ReplyChart Chart(ChartKind kind, string title, string unit, params ChartSeries[] series) =>
            new() { Kind = kind, Title = title, Unit = unit, Labels = labels, Series = series };
        ChartSeries Each(string name, Func<UsageDay, double> value, SeriesTone tone = SeriesTone.Standard) =>
            new(name, [.. report.Days.Select(value)]) { Tone = tone };

        var cards = new List<ReplyChart>
        {
            new()
            {
                Kind = ChartKind.Figures,
                Title = string.Create(CultureInfo.InvariantCulture, $"Last {report.Days.Count} days"),
                Figures =
                [
                    new("Estimated cost", Money(report.CostUsd)),
                    new("Tokens", Count(report.Tokens)),
                    new("Read from cache", report.CachedTokens == 0 ? "–" : Count(report.CachedTokens)),
                    new("Runs", report.Runs.ToString("#,0", CultureInfo.InvariantCulture)),
                    new("Runs that succeeded", report.Runs == 0 ? "–" : $"{Math.Round(100.0 * report.Succeeded / report.Runs)}%"),
                    new("Typical run time", report.RunSeconds == 0 ? "–" : Duration(report.RunSeconds)),
                ],
            },
            Chart(ChartKind.Columns, "Estimated cost", "$", Each("Cost", d => Math.Round(d.CostUsd, 4))),
            Chart(ChartKind.Columns, "Tokens", string.Empty, Each("Sent", d => d.InputTokens), Each("Received", d => d.OutputTokens)),
            Chart(ChartKind.Columns, "Runs", string.Empty,
                Each("Succeeded", d => d.Succeeded, SeriesTone.Good), Each("Failed", d => d.Failed, SeriesTone.Bad)),
            Chart(ChartKind.Lines, "Typical run time", "s", Each("Seconds", d => Math.Round(d.RunSeconds))),
        };

        if (report.Models.Count > 0)
        {
            cards.Add(new ReplyChart
            {
                Kind = ChartKind.Table,
                Title = "By model",
                Columns = ["Model", "Tokens", "Estimated cost"],
                Rows = [.. report.Models.Select(m => (IReadOnlyList<string>)[m.Model, Count(m.Tokens), Money(m.CostUsd)])],
            });
        }
        return cards;
    }

    private static string Money(double usd) =>
        usd is > 0 and < 0.01 ? "<$0.01" : "$" + usd.ToString("#,0.00", CultureInfo.InvariantCulture);

    private static string Count(long value) => value switch
    {
        >= 1_000_000 => (value / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 10_000 => (value / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "K",
        _ => value.ToString("#,0", CultureInfo.InvariantCulture),
    };

    private static string Duration(double seconds)
    {
        var whole = (long)Math.Round(seconds);
        return whole < 60 ? $"{whole}s" : $"{whole / 60}m {whole % 60}s";
    }
}
