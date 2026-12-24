using System.Globalization;
using Sovrant.Runtime.Storage;

namespace Sovrant.Runtime.Permissions;

/// <summary><see cref="IRememberedApprovalStore"/> over the <c>remembered_approvals</c> table (V052).</summary>
internal sealed class SqliteRememberedApprovalStore(ISqliteConnectionFactory connectionFactory, TimeProvider? time = null) : IRememberedApprovalStore
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task AddAsync(
        string userId, string? sessionId, RememberedApprovalKind kind, string value, TimeSpan? lifetime = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentException.ThrowIfNullOrEmpty(value);
        if (sessionId is null && lifetime is null)
            throw new ArgumentException("An approval for every conversation has to expire.", nameof(lifetime));

        var now = _time.GetUtcNow();
        using var connection = connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO remembered_approvals (approval_id, user_id, session_id, kind, value, created_at, expires_at)
            VALUES ($id, $uid, $sid, $kind, $value, $created, $expires)
            ON CONFLICT(user_id, COALESCE(session_id, ''), kind, value) DO UPDATE SET
                created_at = excluded.created_at, expires_at = excluded.expires_at
            """;
        cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
        cmd.Parameters.AddWithValue("$uid", userId);
        cmd.Parameters.AddWithValue("$sid", (object?)sessionId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$kind", ToDb(kind));
        cmd.Parameters.AddWithValue("$value", value);
        cmd.Parameters.AddWithValue("$created", ToDb(now));
        cmd.Parameters.AddWithValue("$expires", lifetime is { } l ? ToDb(now + l) : DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<RememberedApproval>> ListAsync(string userId, string? sessionId = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);

        using var connection = connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT approval_id, session_id, kind, value, created_at, expires_at
              FROM remembered_approvals
             WHERE user_id = $uid
               AND ($sid IS NULL OR session_id IS NULL OR session_id = $sid)
               AND (expires_at IS NULL OR expires_at > $now)
             ORDER BY created_at, value
            """;
        cmd.Parameters.AddWithValue("$uid", userId);
        cmd.Parameters.AddWithValue("$sid", (object?)sessionId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", ToDb(_time.GetUtcNow()));

        var approvals = new List<RememberedApproval>();
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            approvals.Add(new(
                reader.GetString(0),
                userId,
                await reader.IsDBNullAsync(1, ct).ConfigureAwait(false) ? null : reader.GetString(1),
                reader.GetString(2) == "folder" ? RememberedApprovalKind.Folder : RememberedApprovalKind.Command,
                reader.GetString(3),
                FromDb(reader.GetString(4)),
                await reader.IsDBNullAsync(5, ct).ConfigureAwait(false) ? null : FromDb(reader.GetString(5))));
        }

        return approvals;
    }

    public async Task<int> CountAsync(RememberedApprovalKind kind, CancellationToken ct = default)
    {
        using var connection = connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM remembered_approvals WHERE kind = $kind AND (expires_at IS NULL OR expires_at > $now)";
        cmd.Parameters.AddWithValue("$kind", ToDb(kind));
        cmd.Parameters.AddWithValue("$now", ToDb(_time.GetUtcNow()));
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    public async Task<bool> RevokeAsync(string userId, string approvalId, CancellationToken ct = default)
    {
        using var connection = connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM remembered_approvals WHERE approval_id = $id AND user_id = $uid";
        cmd.Parameters.AddWithValue("$id", approvalId);
        cmd.Parameters.AddWithValue("$uid", userId);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    private static string ToDb(RememberedApprovalKind kind) => kind == RememberedApprovalKind.Folder ? "folder" : "command";

    // Fixed width and UTC, so the text sorts like the time.
    private static string ToDb(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static DateTimeOffset FromDb(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}
