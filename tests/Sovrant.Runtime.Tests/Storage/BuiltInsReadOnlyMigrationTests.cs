using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Storage;

namespace Sovrant.Runtime.Tests.Storage;

/// <summary>V058 — what a team had written over Sovrant's own material is kept, apart from it.</summary>
public sealed class BuiltInsReadOnlyMigrationTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"sovrant-v058-{Guid.NewGuid():N}.db");

    [Fact]
    public async Task Team_edits_move_to_skills_of_their_own_and_library_pages()
    {
        await using (var first = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, _dbPath))
            await first.InitializeAsync();

        // Put the database back to how it was before V058, with a team's edits in it.
        Run("""
            DELETE FROM schema_version WHERE version = 58;
            INSERT OR IGNORE INTO users (user_id) VALUES ('u1');
            INSERT INTO workspaces (workspace_id, name, slug, owner_id) VALUES ('w-v058', 'Team', 'team-v058', 'u1');
            INSERT INTO knowledge_pages (knowledge_id, kind, slug, name, tier, body, workspace_id, trigger)
            VALUES ('s1', 'skills', 'architecture-decision', 'architecture-decision', 'User', 'our way', 'global', '/adr'),
                   ('g1', 'guidelines', 'dotnet', '.NET Guidelines', 'User', 'use tabs', '', NULL),
                   ('d1', 'document-templates', 'house-memo', 'House memo', 'User', 'memo body', 'global', NULL);
            """);

        await using (var again = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, _dbPath))
            await again.InitializeAsync();

        Assert.Equal("architecture-decision-yours", Scalar("SELECT name FROM knowledge_pages WHERE knowledge_id = 's1'"));
        Assert.Equal(1L, Scalar("SELECT COUNT(*) FROM knowledge_pages WHERE kind = 'skills' AND slug = 'architecture-decision'"));
        Assert.Equal(0L, Scalar("SELECT COUNT(*) FROM knowledge_pages WHERE kind IN ('guidelines', 'document-templates') AND tier <> 'BuiltIn'"));
        Assert.Equal("use tabs", Scalar(
            "SELECT body FROM library_items WHERE workspace_id = 'w-v058' AND name = '.NET Guidelines (your code template)'"));
        Assert.Equal(1L, Scalar(
            "SELECT COUNT(*) FROM library_chunks c JOIN library_items i ON i.item_id = c.item_id " +
            "WHERE i.workspace_id = 'w-v058' AND i.name = 'House memo (your document template)' AND c.text = 'memo body'"));
    }

    private void Run(string sql)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=False");
        conn.Open();
        return conn;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var path in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }
}
