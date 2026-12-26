using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Sovrant.Runtime.Storage;

namespace Sovrant.Runtime.Library;

internal sealed class SqliteLibraryStore(ISqliteConnectionFactory factory) : ILibraryStore
{
    private const string Columns =
        "i.item_id, i.workspace_id, i.project_id, i.owner_user_id, i.scope, i.kind, i.name, i.file_name, i.use_mode, i.source, "
        + "length(i.body), i.page_count, i.added_at, i.updated_at";

    public async Task SaveAsync(LibraryItem item, IReadOnlyList<LibrarySection>? sections, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        using var conn = factory.CreateConnection();
        using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO library_items (item_id, workspace_id, project_id, owner_user_id, scope, kind, name, file_name,
                                           use_mode, source, body, page_count, added_at, updated_at)
                VALUES ($id, $ws, $project, $owner, $scope, $kind, $name, $file, $use, $source, COALESCE($body, ''), $pages, $added, $updated)
                ON CONFLICT(item_id) DO UPDATE SET
                    project_id = $project, scope = $scope, name = $name, file_name = $file, use_mode = $use,
                    body = COALESCE($body, body), page_count = $pages, updated_at = $updated
                """;
            Add(cmd, "$id", item.ItemId);
            Add(cmd, "$ws", item.WorkspaceId);
            Add(cmd, "$project", item.ProjectId);
            Add(cmd, "$owner", item.OwnerUserId);
            Add(cmd, "$scope", Lower(item.Scope.ToString()));
            Add(cmd, "$kind", Lower(item.Kind.ToString()));
            Add(cmd, "$name", item.Name);
            Add(cmd, "$file", item.FileName);
            Add(cmd, "$use", Lower(item.Use.ToString()));
            Add(cmd, "$source", item.Source);
            Add(cmd, "$body", sections is null ? null : string.Join("\n\n", sections.Select(s => s.Text)));
            Add(cmd, "$pages", item.PageCount);
            Add(cmd, "$added", item.AddedAt.ToString("o", CultureInfo.InvariantCulture));
            Add(cmd, "$updated", item.UpdatedAt.ToString("o", CultureInfo.InvariantCulture));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (sections is not null)
        {
            using (var clear = conn.CreateCommand())
            {
                clear.Transaction = tx;
                clear.CommandText = "DELETE FROM library_chunks WHERE item_id = $id";
                Add(clear, "$id", item.ItemId);
                await clear.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            var seq = 0;
            foreach (var chunk in LibraryChunker.Split(sections))
            {
                using var insert = conn.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = "INSERT INTO library_chunks (item_id, seq, location, text) VALUES ($id, $seq, $loc, $text)";
                Add(insert, "$id", item.ItemId);
                Add(insert, "$seq", seq++);
                Add(insert, "$loc", chunk.Location);
                Add(insert, "$text", chunk.Text);
                await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<LibraryItem?> GetAsync(string itemId, CancellationToken ct = default)
    {
        using var conn = factory.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM library_items i WHERE i.item_id = $id";
        Add(cmd, "$id", itemId);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async Task<IReadOnlyList<LibraryItem>> ListAsync(string workspaceId, CancellationToken ct = default)
    {
        using var conn = factory.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM library_items i WHERE i.workspace_id = $ws ORDER BY i.updated_at DESC";
        Add(cmd, "$ws", workspaceId);
        var items = new List<LibraryItem>();
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            items.Add(Read(reader));
        return items;
    }

    public async Task<bool> DeleteAsync(string itemId, CancellationToken ct = default)
    {
        using var conn = factory.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM library_items WHERE item_id = $id";
        Add(cmd, "$id", itemId);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task<string> GetTextAsync(string itemId, CancellationToken ct = default)
    {
        using var conn = factory.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT body FROM library_items WHERE item_id = $id";
        Add(cmd, "$id", itemId);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) as string ?? string.Empty;
    }

    public async Task<IReadOnlyList<LibraryHit>> ReadAsync(LibraryItem item, int fromSeq, int count, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        using var conn = factory.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT seq, location, text FROM library_chunks WHERE item_id = $id AND seq >= $from ORDER BY seq LIMIT $n";
        Add(cmd, "$id", item.ItemId);
        Add(cmd, "$from", fromSeq);
        Add(cmd, "$n", count);
        var hits = new List<LibraryHit>();
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            hits.Add(new LibraryHit(item, reader.GetInt32(0), reader.GetString(1), reader.GetString(2)));
        return hits;
    }

    public async Task<IReadOnlyList<LibraryHit>> SearchAsync(LibraryFilter filter, string query, int limit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var match = MatchExpression(query);
        if (match.Length == 0)
            return [];

        using var conn = factory.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            SELECT {Columns}, c.seq, c.location, c.text
            FROM library_chunks_fts
            JOIN library_chunks c ON c.chunk_id = library_chunks_fts.rowid
            JOIN library_items i ON i.item_id = c.item_id
            WHERE library_chunks_fts MATCH $q
              AND i.workspace_id = $ws AND i.use_mode <> 'off'
              AND (i.scope = 'team'
                   OR (i.scope = 'project' AND i.project_id = $project)
                   OR (i.scope = 'me' AND i.owner_user_id = $owner))
            ORDER BY bm25(library_chunks_fts)
            LIMIT $n
            """;
        Add(cmd, "$q", match);
        Add(cmd, "$ws", filter.WorkspaceId);
        Add(cmd, "$project", filter.ProjectId);
        Add(cmd, "$owner", filter.OwnerUserId);
        Add(cmd, "$n", limit);
        var hits = new List<LibraryHit>();
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            hits.Add(new LibraryHit(Read(reader), reader.GetInt32(14), reader.GetString(15), reader.GetString(16)));
        return hits;
    }

    // Each word is quoted, so nothing typed is read as FTS syntax. Any word may match; bm25 ranks passages with more first.
    internal static string MatchExpression(string query)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var c in (query ?? string.Empty) + " ")
        {
            if (char.IsLetterOrDigit(c))
            {
                word.Append(c);
                continue;
            }
            if (word.Length > 1) words.Add(word.ToString());
            word.Clear();
        }
        return string.Join(" OR ", words.Distinct(StringComparer.OrdinalIgnoreCase).Take(24).Select(w => $"\"{w}\""));
    }

#pragma warning disable CA1308 // the values stored in the table are lower case
    private static string Lower(string value) => value.ToLowerInvariant();
#pragma warning restore CA1308

    private static void Add(SqliteCommand cmd, string name, object? value) => cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static LibraryItem Read(SqliteDataReader r) => new(
        r.GetString(0),
        r.GetString(1),
        r.IsDBNull(2) ? null : r.GetString(2),
        r.GetString(3),
        Enum.Parse<LibraryScope>(r.GetString(4), ignoreCase: true),
        Enum.Parse<LibraryKind>(r.GetString(5), ignoreCase: true),
        r.GetString(6),
        r.IsDBNull(7) ? null : r.GetString(7),
        Enum.Parse<LibraryUse>(r.GetString(8), ignoreCase: true),
        r.GetString(9),
        r.GetInt32(10),
        r.IsDBNull(11) ? null : r.GetInt32(11),
        DateTimeOffset.Parse(r.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        DateTimeOffset.Parse(r.GetString(13), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
}
