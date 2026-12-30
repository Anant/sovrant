using System.Globalization;
using Microsoft.Data.Sqlite;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Storage;

#pragma warning disable CA1308 // stored as lowercase words
namespace Sovrant.Runtime.Skills;

/// <summary>Team skills and their files in SQLite.</summary>
internal sealed class SqliteSkillStore(ISqliteConnectionFactory factory)
{
    private const string Columns =
        "skill_id, workspace_id, project_id, owner_user_id, scope, name, description, command, instructions, use_when, "
        + "source, source_url, source_path, source_commit, update_commit, scripts_allowed_by, added_by_name, added_at, updated_at";

    /// <summary>Saves the skill; <paramref name="files"/> replaces its files when given.</summary>
    public async Task SaveAsync(TeamSkill skill, IReadOnlyList<SkillFile>? files, CancellationToken ct)
    {
        using var conn = factory.CreateConnection();
        using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        using (var cmd = Command(conn, tx, $"""
            INSERT INTO team_skills ({Columns})
            VALUES ($id, $ws, $project, $owner, $scope, $name, $description, $command, $instructions, $use,
                    $source, $url, $path, $commit, $update, $allowed, $byName, $added, $updated)
            ON CONFLICT(skill_id) DO UPDATE SET
                project_id = $project, scope = $scope, name = $name, description = $description, command = $command,
                instructions = $instructions, use_when = $use, source_commit = $commit, update_commit = $update,
                scripts_allowed_by = $allowed, updated_at = $updated
            """,
            ("$id", skill.SkillId), ("$ws", skill.WorkspaceId), ("$project", skill.ProjectId), ("$owner", skill.OwnerUserId),
            ("$scope", Lower(skill.Scope)), ("$name", skill.Name), ("$description", skill.Description), ("$command", skill.Command),
            ("$instructions", skill.Instructions), ("$use", Lower(skill.Use)), ("$source", Lower(skill.Origin.Kind)),
            ("$url", skill.Origin.Url), ("$path", skill.Origin.Path), ("$commit", skill.Origin.Commit), ("$update", skill.UpdateCommit),
            ("$allowed", skill.ScriptsAllowedBy), ("$byName", skill.AddedByName),
            ("$added", skill.AddedAt.ToString("o", CultureInfo.InvariantCulture)),
            ("$updated", skill.UpdatedAt.ToString("o", CultureInfo.InvariantCulture))))
        {
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (files is not null)
        {
            using (var clear = Command(conn, tx, "DELETE FROM team_skill_files WHERE skill_id = $id", ("$id", skill.SkillId)))
                await clear.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            foreach (var file in files)
            {
                using var insert = Command(conn, tx,
                    "INSERT INTO team_skill_files (skill_id, path, content, is_script) VALUES ($id, $path, $content, $script)",
                    ("$id", skill.SkillId), ("$path", file.Path), ("$content", file.Content), ("$script", file.IsScript ? 1 : 0));
                await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<TeamSkill>> ListAsync(string workspaceId, CancellationToken ct) => ReadAsync(workspaceId, "s.workspace_id = $ws", ct);

    /// <summary>A workspace's skills, and those with scripts in every other one.</summary>
    public Task<IReadOnlyList<TeamSkill>> ListWithScriptsElsewhereAsync(string workspaceId, CancellationToken ct) => ReadAsync(workspaceId,
        "s.workspace_id = $ws OR EXISTS (SELECT 1 FROM team_skill_files x WHERE x.skill_id = s.skill_id AND x.is_script = 1)", ct);

    private async Task<IReadOnlyList<TeamSkill>> ReadAsync(string workspaceId, string where, CancellationToken ct)
    {
        using var conn = factory.CreateConnection();
        var files = new Dictionary<string, List<(string Path, bool Script)>>(StringComparer.Ordinal);
        using (var cmd = Command(conn, null,
            $"SELECT f.skill_id, f.path, f.is_script FROM team_skill_files f JOIN team_skills s ON s.skill_id = f.skill_id WHERE {where} ORDER BY f.path",
            ("$ws", workspaceId)))
        using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (!files.TryGetValue(reader.GetString(0), out var list))
                    files[reader.GetString(0)] = list = [];
                list.Add((reader.GetString(1), reader.GetInt64(2) != 0));
            }
        }

        var skills = new List<TeamSkill>();
        using (var cmd = Command(conn, null, $"SELECT {Columns} FROM team_skills s WHERE {where} ORDER BY name", ("$ws", workspaceId)))
        using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var mine = files.GetValueOrDefault(reader.GetString(0)) ?? [];
                skills.Add(new TeamSkill(
                    reader.GetString(0), reader.GetString(1), Text(reader, 2), reader.GetString(3),
                    Enum.Parse<LibraryScope>(reader.GetString(4), ignoreCase: true), reader.GetString(5), reader.GetString(6),
                    reader.GetString(7), reader.GetString(8), Enum.Parse<SkillUse>(reader.GetString(9), ignoreCase: true),
                    new SkillOrigin(Enum.Parse<SkillSourceKind>(reader.GetString(10), ignoreCase: true), Text(reader, 11), Text(reader, 12), Text(reader, 13)),
                    Text(reader, 14), Text(reader, 15), reader.GetString(16), Date(reader, 17), Date(reader, 18),
                    mine.Select(f => f.Path).ToList(), mine.Where(f => f.Script).Select(f => f.Path).ToList()));
            }
        }
        return skills;
    }

    public async Task<IReadOnlyList<SkillFile>> FilesAsync(string skillId, CancellationToken ct)
    {
        using var conn = factory.CreateConnection();
        using var cmd = Command(conn, null, "SELECT path, content, is_script FROM team_skill_files WHERE skill_id = $id ORDER BY path", ("$id", skillId));
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var files = new List<SkillFile>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            files.Add(new SkillFile(reader.GetString(0), (byte[])reader.GetValue(1), reader.GetInt64(2) != 0));
        return files;
    }

    public Task DeleteAsync(string skillId, CancellationToken ct) =>
        RunAsync("DELETE FROM team_skills WHERE skill_id = $id", ct, ("$id", skillId));

    public async Task<IReadOnlyList<string>> SessionAsync(string sessionId, CancellationToken ct)
    {
        using var conn = factory.CreateConnection();
        using var cmd = Command(conn, null, "SELECT skill FROM session_skills WHERE session_id = $id ORDER BY skill", ("$id", sessionId));
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var ids = new List<string>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            ids.Add(reader.GetString(0));
        return ids;
    }

    public async Task SetSessionAsync(string sessionId, IReadOnlyCollection<string> skills, CancellationToken ct)
    {
        using var conn = factory.CreateConnection();
        using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        using (var clear = Command(conn, tx, "DELETE FROM session_skills WHERE session_id = $id", ("$id", sessionId)))
            await clear.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        foreach (var skill in skills.Distinct(StringComparer.Ordinal))
        {
            using var insert = Command(conn, tx, "INSERT INTO session_skills (session_id, skill) VALUES ($id, $skill)", ("$id", sessionId), ("$skill", skill));
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> GitAdminsOnlyAsync(string workspaceId, CancellationToken ct)
    {
        using var conn = factory.CreateConnection();
        using var cmd = Command(conn, null, "SELECT git_admins_only FROM skill_settings WHERE workspace_id = $ws", ("$ws", workspaceId));
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is long value && value != 0;
    }

    public Task SetGitAdminsOnlyAsync(string workspaceId, bool value, CancellationToken ct) =>
        RunAsync("INSERT INTO skill_settings (workspace_id, git_admins_only) VALUES ($ws, $v) ON CONFLICT(workspace_id) DO UPDATE SET git_admins_only = $v",
            ct, ("$ws", workspaceId), ("$v", value ? 1 : 0));

    private async Task RunAsync(string sql, CancellationToken ct, params (string, object?)[] values)
    {
        using var conn = factory.CreateConnection();
        using var cmd = Command(conn, null, sql, values);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static SqliteCommand Command(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] values)
    {
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
#pragma warning disable CA2100 // the text is fixed in this file; values are parameters
        cmd.CommandText = sql;
#pragma warning restore CA2100
        foreach (var (name, value) in values)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private static string Lower<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();

    private static string? Text(SqliteDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetString(i);

    private static DateTimeOffset Date(SqliteDataReader reader, int i) =>
        DateTimeOffset.Parse(reader.GetString(i), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
