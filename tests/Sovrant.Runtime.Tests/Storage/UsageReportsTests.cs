using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Metrics;

namespace Sovrant.Runtime.Tests.Storage;

public sealed class UsageReportsTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"sovrant-usage-{Guid.NewGuid():N}.db");
    private readonly SqliteStorageProvider _storage;

    public UsageReportsTests() => _storage = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, _path);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    [Fact]
    public async Task Adds_up_one_persons_days_and_leaves_stopped_and_member_runs_out()
    {
        await _storage.InitializeAsync();
        var store = new SqliteTokenUsageStore(_storage);
        await store.RecordAsync(new TokenUsageRecord("s1", "big", 100, 20, 0.5m, "alex@example.com"));
        await store.RecordAsync(new TokenUsageRecord("s2", "small", 10, 5, null, "alex@example.com"));
        await store.RecordAsync(new TokenUsageRecord("s3", "big", 7, 3, 2m, "sam@example.com"));
        Run("r1", "alex@example.com", "succeeded", null, 10);
        Run("r2", "alex@example.com", "failed", null, 30);
        Run("r3", "alex@example.com", "cancelled", null, 5);
        Run("r4", "alex@example.com", "succeeded", "r1", 900);

        var mine = await new SqliteUsageReports(_storage).GetAsync("alex@example.com", 7);
        var all = await new SqliteUsageReports(_storage).GetAsync(null, 7);

        Assert.Equal(7, mine.Days.Count);
        Assert.Equal(135, mine.Tokens);
        Assert.Equal(0.5, mine.CostUsd, 6);
        Assert.Equal((1, 1), (mine.Succeeded, mine.Failed));
        Assert.Equal(20, mine.RunSeconds, 3);
        Assert.Equal(["big", "small"], mine.Models.Select(m => m.Model));
        Assert.Equal(2.5, all.CostUsd, 6);
        Assert.True((await new SqliteUsageReports(_storage).GetAsync("nobody", 7)).IsEmpty);
    }

    [Fact]
    public async Task A_turn_with_no_person_named_counts_for_whoever_owns_the_conversation()
    {
        await _storage.InitializeAsync();
        using (var connection = ((ISqliteConnectionFactory)_storage).CreateConnection())
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO sessions (session_id, user_id, model, started_at, updated_at)
                VALUES ('s1', 'alex@example.com', 'big', datetime('now'), datetime('now'))
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        await new SqliteTokenUsageStore(_storage).RecordAsync(new TokenUsageRecord("s1", "big", 100, 20, 0.5m));

        Assert.Equal(120, (await new SqliteUsageReports(_storage).GetAsync("alex@example.com", 7)).Tokens);
    }

    private void Run(string id, string user, string status, string? parent, int seconds)
    {
        using var connection = ((ISqliteConnectionFactory)_storage).CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO agent_runs (run_id, parent_run_id, workspace_id, user_id, kind, status, started_at, ended_at)
            VALUES ($id, $parent, 'w', $user, 'delegation', $status, $start, $end)
            """;
        var start = DateTime.UtcNow.AddMinutes(-20);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$parent", (object?)parent ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$user", user);
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$start", start.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$end", start.AddSeconds(seconds).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }
}
