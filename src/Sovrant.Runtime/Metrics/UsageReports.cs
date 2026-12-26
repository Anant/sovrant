using System.Globalization;
using Sovrant.Runtime.Storage;

namespace Sovrant.Runtime.Metrics;

/// <summary>One day of use. Run time is the middle one of that day's runs, in seconds; 0 when there were none.</summary>
public sealed record UsageDay(DateOnly Date, double CostUsd, long InputTokens, long OutputTokens, int Succeeded, int Failed, double RunSeconds)
{
    /// <summary>The part of <see cref="InputTokens"/> the provider read from its cache.</summary>
    public long CachedTokens { get; init; }
}

/// <summary>What one model used.</summary>
public sealed record UsageModel(string Model, long Tokens, double CostUsd);

/// <summary>Use over a number of days, oldest day first, with every day present.</summary>
public sealed record UsageReport(IReadOnlyList<UsageDay> Days, IReadOnlyList<UsageModel> Models, int Succeeded, int Failed, double RunSeconds)
{
    public double CostUsd => Days.Sum(d => d.CostUsd);

    public long Tokens => Days.Sum(d => d.InputTokens + d.OutputTokens);

    public long CachedTokens => Days.Sum(d => d.CachedTokens);

    public int Runs => Succeeded + Failed;

    public bool IsEmpty => Tokens == 0 && Runs == 0;
}

/// <summary>
/// Phase 150: the numbers behind the usage charts. Totals only: nothing here says what anyone wrote.
/// </summary>
public interface IUsageReports
{
    /// <param name="userId">Whose use, or null for everyone's; the caller decides who may ask for that.</param>
    /// <param name="days">How many days, ending today.</param>
    /// <param name="ct">Cancellation.</param>
    Task<UsageReport> GetAsync(string? userId, int days, CancellationToken ct = default);
}

/// <summary>
/// Reads turns from <c>token_usage</c>, and runs from the run ledger and the workflows. Runs stopped by a person are
/// neither a success nor a failure, so they are left out. Workflows count as runs but not towards run time, since they
/// wait for people.
/// </summary>
internal sealed class SqliteUsageReports(ISqliteConnectionFactory connections, TimeProvider? time = null) : IUsageReports
{
    public async Task<UsageReport> GetAsync(string? userId, int days, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        var clock = time ?? TimeProvider.System;
        var zone = clock.LocalTimeZone;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
        var first = today.AddDays(1 - days);
        // A day earlier than needed, so that no time zone cuts off the first morning.
        var since = first.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var cost = new Dictionary<DateOnly, double>();
        var input = new Dictionary<DateOnly, long>();
        var output = new Dictionary<DateOnly, long>();
        var cached = new Dictionary<DateOnly, long>();
        var models = new Dictionary<string, (long Tokens, double Cost)>(StringComparer.Ordinal);
        var succeeded = new Dictionary<DateOnly, int>();
        var failed = new Dictionary<DateOnly, int>();
        var seconds = new Dictionary<DateOnly, List<double>>();

        DateOnly? DayOf(DateTimeOffset at)
        {
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
            return day >= first && day <= today ? day : null;
        }

        using var connection = connections.CreateConnection();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT recorded_at, model, input_tokens, output_tokens, COALESCE(cost_usd, 0), cached_tokens
                FROM token_usage WHERE recorded_at >= $since AND ($uid IS NULL OR user_id = $uid)
                """;
            cmd.Parameters.AddWithValue("$since", since);
            cmd.Parameters.AddWithValue("$uid", (object?)userId ?? DBNull.Value);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (Parse(reader.GetString(0)) is not { } at || DayOf(at) is not { } day) continue;
                var model = reader.GetString(1);
                long sent = reader.GetInt64(2), received = reader.GetInt64(3);
                var usd = reader.GetDouble(4);
                cost[day] = cost.GetValueOrDefault(day) + usd;
                input[day] = input.GetValueOrDefault(day) + sent;
                output[day] = output.GetValueOrDefault(day) + received;
                cached[day] = cached.GetValueOrDefault(day) + reader.GetInt64(5);
                var sum = models.GetValueOrDefault(model);
                models[model] = (sum.Tokens + sent + received, sum.Cost + usd);
            }
        }

        using (var cmd = connection.CreateCommand())
        {
            // A team's run and its members' runs are one run to the person who started it.
            cmd.CommandText = """
                SELECT status, started_at, ended_at, 1 FROM agent_runs
                WHERE parent_run_id IS NULL AND started_at >= $since AND ($uid IS NULL OR user_id = $uid)
                UNION ALL
                SELECT status, created_at, completed_at, 0 FROM workflows
                WHERE created_at >= $since AND ($uid IS NULL OR owner_user_id = $uid)
                """;
            cmd.Parameters.AddWithValue("$since", since);
            cmd.Parameters.AddWithValue("$uid", (object?)userId ?? DBNull.Value);
            using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var status = reader.GetString(0).ToUpperInvariant();
                var counts = status is "SUCCEEDED" or "COMPLETED" ? succeeded : status == "FAILED" ? failed : null;
                if (counts is null || Parse(reader.GetString(1)) is not { } started || DayOf(started) is not { } day) continue;
                counts[day] = counts.GetValueOrDefault(day) + 1;

                if (reader.GetInt64(3) != 1 || await reader.IsDBNullAsync(2, ct).ConfigureAwait(false)
                    || Parse(reader.GetString(2)) is not { } ended || ended < started) continue;
                if (!seconds.TryGetValue(day, out var list)) seconds[day] = list = [];
                list.Add((ended - started).TotalSeconds);
            }
        }

        var each = Enumerable.Range(0, days).Select(first.AddDays)
            .Select(day => new UsageDay(
                day, cost.GetValueOrDefault(day), input.GetValueOrDefault(day), output.GetValueOrDefault(day),
                succeeded.GetValueOrDefault(day), failed.GetValueOrDefault(day),
                seconds.TryGetValue(day, out var list) ? Middle(list) : 0)
            {
                CachedTokens = cached.GetValueOrDefault(day),
            })
            .ToList();

        return new UsageReport(
            each,
            [.. models.Select(m => new UsageModel(m.Key, m.Value.Tokens, m.Value.Cost)).OrderByDescending(m => m.Tokens)],
            succeeded.Values.Sum(),
            failed.Values.Sum(),
            Middle([.. seconds.Values.SelectMany(v => v)]));
    }

    private static DateTimeOffset? Parse(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    private static double Middle(List<double> values)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        var half = values.Count / 2;
        return values.Count % 2 == 1 ? values[half] : (values[half - 1] + values[half]) / 2;
    }
}
