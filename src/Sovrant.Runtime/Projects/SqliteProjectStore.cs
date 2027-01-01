using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Projects;

/// <summary>SQLite-backed implementation of <see cref="IProjectService"/>.</summary>
[SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "Database stores enum values as lowercase by convention.")]
internal sealed class SqliteProjectStore : IProjectService
{
    private readonly ISqliteConnectionFactory _connectionFactory;
    private readonly IWorkspaceService _workspaceService;

    public SqliteProjectStore(ISqliteConnectionFactory connectionFactory, IWorkspaceService workspaceService)
    {
        _connectionFactory = connectionFactory;
        _workspaceService = workspaceService;
    }

    // ── Project CRUD ───────────────────────────────────────────────────────

    public async Task<Project> CreateAsync(string workspaceId, string name, string slug, string? description = null,
        string? creatorUserId = null, ProjectVisibility visibility = ProjectVisibility.Team, CancellationToken ct = default)
    {
        var project = new Project
        {
            ProjectId = $"proj-{Guid.NewGuid():N}",
            WorkspaceId = workspaceId,
            Name = name,
            Slug = slug,
            Description = description,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            Visibility = visibility,
        };

        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO projects (project_id, workspace_id, name, slug, description, created_at, updated_at, visibility)
            VALUES ($pid, $wid, $name, $slug, $desc, $created, $updated, $vis)
            """;
        cmd.Parameters.AddWithValue("$vis", VisibilityToDb(visibility));
        cmd.Parameters.AddWithValue("$pid", project.ProjectId);
        cmd.Parameters.AddWithValue("$wid", project.WorkspaceId);
        cmd.Parameters.AddWithValue("$name", project.Name);
        cmd.Parameters.AddWithValue("$slug", project.Slug);
        cmd.Parameters.AddWithValue("$desc", (object?)project.Description ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", Ts(project.CreatedAt));
        cmd.Parameters.AddWithValue("$updated", Ts(project.UpdatedAt));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        // New projects ask before using a folder on disk (Phase 161). Older ones keep having no limit.
        await SetConfigAsync(project.ProjectId, new Dictionary<string, string> { [Folders.FolderKeys.Folders] = "[]" }, ct).ConfigureAwait(false);

        // The creator is the Lead. A creator who isn't in the workspace can't be added; the project then has no Lead.
        if (creatorUserId is not null)
            await AppointLeadAsync(project.ProjectId, creatorUserId, ct).ConfigureAwait(false);

        return project;
    }

    public async Task<Project?> GetAsync(string projectId, CancellationToken ct = default)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT project_id, workspace_id, name, slug, description, created_at, updated_at, archived_at, visibility
            FROM projects WHERE project_id = $pid
            """;
        cmd.Parameters.AddWithValue("$pid", projectId);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? await ReadProjectAsync(reader, ct).ConfigureAwait(false) : null;
    }

    public async Task<IReadOnlyList<Project>> ListAsync(string workspaceId, bool includeArchived = false, CancellationToken ct = default)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        var sql = "SELECT project_id, workspace_id, name, slug, description, created_at, updated_at, archived_at, visibility FROM projects WHERE workspace_id = $wid";
        if (!includeArchived)
            sql += " AND archived_at IS NULL";
        sql += " ORDER BY name ASC";
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$wid", workspaceId);

        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var results = new List<Project>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            results.Add(await ReadProjectAsync(reader, ct).ConfigureAwait(false));
        return results;
    }

    public async Task<IReadOnlyList<Project>> ListVisibleAsync(string workspaceId, string userId, bool includeArchived = false, CancellationToken ct = default)
    {
        var role = await _workspaceService.GetMemberRoleAsync(workspaceId, userId, ct).ConfigureAwait(false);
        if (role is null)
            return [];

        var all = await ListAsync(workspaceId, includeArchived, ct).ConfigureAwait(false);
        if (role is WorkspaceRole.Owner or WorkspaceRole.Admin || all.All(p => p.Visibility == ProjectVisibility.Team))
            return all;

        // One query for the Private projects this person is on, instead of one per project.
        var memberOf = new HashSet<string>(StringComparer.Ordinal);
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT project_id FROM project_members WHERE user_id = $uid";
        cmd.Parameters.AddWithValue("$uid", userId);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            memberOf.Add(reader.GetString(0));

        return all.Where(p => p.Visibility == ProjectVisibility.Team || memberOf.Contains(p.ProjectId)).ToList();
    }

    public async Task<ProjectDeleteImpact?> GetDeleteImpactAsync(string projectId, string? viewerUserId = null, CancellationToken ct = default)
    {
        if (await GetAsync(projectId, ct).ConfigureAwait(false) is null)
            return null;

        using var connection = _connectionFactory.CreateConnection();
        async Task<int> CountAsync(string sql, string? extraParam = null)
        {
            using var cmd = connection.CreateCommand();
#pragma warning disable CA2100 // constant SQL; values are bound as parameters
            cmd.CommandText = sql;
#pragma warning restore CA2100
            cmd.Parameters.AddWithValue("$pid", projectId);
            if (extraParam is not null)
                cmd.Parameters.AddWithValue("$viewer", extraParam);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }

        return new ProjectDeleteImpact
        {
            Conversations = await CountAsync("SELECT COUNT(*) FROM sessions WHERE project_id = $pid").ConfigureAwait(false),
            ConversationsOfOthers = viewerUserId is null
                ? 0
                : await CountAsync("SELECT COUNT(*) FROM sessions WHERE project_id = $pid AND user_id <> $viewer", viewerUserId).ConfigureAwait(false),
            Folders = await CountAsync("SELECT COUNT(*) FROM session_folders WHERE project_id = $pid").ConfigureAwait(false),
            Members = await CountAsync("SELECT COUNT(*) FROM project_members WHERE project_id = $pid").ConfigureAwait(false),
            MemoryEntries = await CountAsync("SELECT COUNT(*) FROM workspace_memory WHERE project_id = $pid").ConfigureAwait(false),
        };
    }

    public async Task<Project?> UpdateAsync(string projectId, string? name = null, string? slug = null, string? description = null, CancellationToken ct = default)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE projects
            SET name = COALESCE($name, name),
                slug = COALESCE($slug, slug),
                description = COALESCE($desc, description),
                updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE project_id = $pid
            """;
        cmd.Parameters.AddWithValue("$pid", projectId);
        cmd.Parameters.AddWithValue("$name", (object?)name ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$slug", (object?)slug ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$desc", (object?)description ?? DBNull.Value);
        var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return affected > 0 ? await GetAsync(projectId, ct).ConfigureAwait(false) : null;
    }

    public async Task<bool> ArchiveAsync(string projectId, CancellationToken ct = default)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE projects
            SET archived_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now'),
                updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE project_id = $pid AND archived_at IS NULL
            """;
        cmd.Parameters.AddWithValue("$pid", projectId);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task<bool> UnarchiveAsync(string projectId, CancellationToken ct = default)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE projects
            SET archived_at = NULL,
                updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE project_id = $pid AND archived_at IS NOT NULL
            """;
        cmd.Parameters.AddWithValue("$pid", projectId);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task<bool> DeleteAsync(string projectId, CancellationToken ct = default)
    {
        using var connection = _connectionFactory.CreateConnection();

        // Verify project exists.
        using var check = connection.CreateCommand();
        check.CommandText = "SELECT workspace_id FROM projects WHERE project_id = $pid";
        check.Parameters.AddWithValue("$pid", projectId);
        if (await check.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
            return false;

        using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Conversations are never deleted with a project: they move to "No project" and out of the project's folders.
        using (var moveSessions = connection.CreateCommand())
        {
            moveSessions.Transaction = (Microsoft.Data.Sqlite.SqliteTransaction)tx;
            moveSessions.CommandText = "UPDATE sessions SET project_id = NULL, folder_id = NULL WHERE project_id = $pid";
            moveSessions.Parameters.AddWithValue("$pid", projectId);
            await moveSessions.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // Folders live inside a project; with the conversations gone from them they are deleted too. Detach the tree first
        // so the parent_folder_id foreign key never sees a dangling parent.
        using (var delFolders = connection.CreateCommand())
        {
            delFolders.Transaction = (Microsoft.Data.Sqlite.SqliteTransaction)tx;
            delFolders.CommandText = "UPDATE session_folders SET parent_folder_id = NULL WHERE project_id = $pid";
            delFolders.Parameters.AddWithValue("$pid", projectId);
            await delFolders.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            delFolders.CommandText = "DELETE FROM session_folders WHERE project_id = $pid";
            await delFolders.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // Delete project-scoped workspace memory.
        using var delMem = connection.CreateCommand();
        delMem.Transaction = (Microsoft.Data.Sqlite.SqliteTransaction)tx;
        delMem.CommandText = "DELETE FROM workspace_memory WHERE project_id = $pid";
        delMem.Parameters.AddWithValue("$pid", projectId);
        await delMem.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        // Phase 169 - what only this project could read goes with it.
        using var delLibrary = connection.CreateCommand();
        delLibrary.Transaction = (Microsoft.Data.Sqlite.SqliteTransaction)tx;
        delLibrary.CommandText = "DELETE FROM library_items WHERE project_id = $pid";
        delLibrary.Parameters.AddWithValue("$pid", projectId);
        await delLibrary.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        // Delete project config, members, then project.
        foreach (var table in new[] { "project_config", "project_members" })
        {
            using var del = connection.CreateCommand();
            del.Transaction = (Microsoft.Data.Sqlite.SqliteTransaction)tx;
#pragma warning disable CA2100 // Table names are from a static span, not user input
            del.CommandText = $"DELETE FROM {table} WHERE project_id = $pid";
#pragma warning restore CA2100
            del.Parameters.AddWithValue("$pid", projectId);
            await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        using var delProj = connection.CreateCommand();
        delProj.Transaction = (Microsoft.Data.Sqlite.SqliteTransaction)tx;
        delProj.CommandText = "DELETE FROM projects WHERE project_id = $pid";
        delProj.Parameters.AddWithValue("$pid", projectId);
        await delProj.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return true;
    }

    // ── Membership ─────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<ProjectMember>> ListMembersAsync(string projectId, CancellationToken ct = default)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT project_id, user_id, role, joined_at
            FROM project_members WHERE project_id = $pid
            ORDER BY joined_at ASC
            """;
        cmd.Parameters.AddWithValue("$pid", projectId);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var results = new List<ProjectMember>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            results.Add(new ProjectMember
            {
                ProjectId = reader.GetString(0),
                UserId = reader.GetString(1),
                Role = Enum.TryParse<ProjectRole>(reader.GetString(2), ignoreCase: true, out var r) ? r : ProjectRole.Contributor,
                JoinedAt = ParseTs(reader.GetString(3)),
            });
        }
        return results;
    }

    public async Task<bool> AddMemberAsync(string projectId, string userId, ProjectRole role, CancellationToken ct = default)
    {
        // Verify user is a workspace member first.
        var project = await GetAsync(projectId, ct).ConfigureAwait(false);
        if (project is null)
            return false;

        var isMember = await _workspaceService.IsMemberAsync(project.WorkspaceId, userId, ct).ConfigureAwait(false);
        if (!isMember)
            return false;

        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO project_members (project_id, user_id, role, joined_at)
            VALUES ($pid, $uid, $role, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
            """;
        cmd.Parameters.AddWithValue("$pid", projectId);
        cmd.Parameters.AddWithValue("$uid", userId);
        cmd.Parameters.AddWithValue("$role", role.ToString().ToLowerInvariant());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> RemoveMemberAsync(string projectId, string userId, CancellationToken ct = default)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM project_members WHERE project_id = $pid AND user_id = $uid";
        cmd.Parameters.AddWithValue("$pid", projectId);
        cmd.Parameters.AddWithValue("$uid", userId);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async Task<bool> HasAccessAsync(string projectId, string userId, CancellationToken ct = default)
    {
        var project = await GetAsync(projectId, ct).ConfigureAwait(false);
        if (project is null)
            return false;

        var role = await _workspaceService.GetMemberRoleAsync(project.WorkspaceId, userId, ct).ConfigureAwait(false);
        if (role is null)
            return false;

        // Team: every workspace member. Private: members and workspace admins (ProjectAccessRules.CanOpen).
        var members = project.Visibility == ProjectVisibility.Private
            ? await ListMembersAsync(projectId, ct).ConfigureAwait(false)
            : [];
        return ProjectAccessRules.CanOpen(project, members, userId, isWorkspaceMember: true, isWorkspaceAdmin: role is WorkspaceRole.Owner or WorkspaceRole.Admin);
    }

    public async Task<Project> SetVisibilityAsync(string projectId, string actingUserId, ProjectVisibility visibility, IReadOnlyCollection<string>? keepUserIds = null, CancellationToken ct = default)
    {
        var project = await GetAsync(projectId, ct).ConfigureAwait(false) ?? throw new ProjectException(ProjectError.NotFound);
        var members = await ListMembersAsync(projectId, ct).ConfigureAwait(false);
        if (ProjectAccessRules.CheckSetVisibility(members, actingUserId) is { } refused)
            throw new ProjectException(refused);

        using var connection = _connectionFactory.CreateConnection();
        using var tx = (Microsoft.Data.Sqlite.SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        if (visibility == ProjectVisibility.Private)
        {
            // Exactly the chosen people plus the Leads stay. Only workspace members can be added, and nobody is added unasked.
            var stays = new HashSet<string>(keepUserIds ?? [], StringComparer.Ordinal);
            stays.UnionWith(members.Where(m => m.Role == ProjectRole.Lead).Select(m => m.UserId));

            foreach (var gone in members.Where(m => !stays.Contains(m.UserId)))
            {
                using var del = connection.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM project_members WHERE project_id = $pid AND user_id = $uid";
                del.Parameters.AddWithValue("$pid", projectId);
                del.Parameters.AddWithValue("$uid", gone.UserId);
                await del.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            foreach (var userId in stays.Where(u => members.All(m => m.UserId != u)))
            {
                if (!await _workspaceService.IsMemberAsync(project.WorkspaceId, userId, ct).ConfigureAwait(false))
                    continue;
                using var add = connection.CreateCommand();
                add.Transaction = tx;
                add.CommandText = """
                    INSERT OR IGNORE INTO project_members (project_id, user_id, role, joined_at)
                    VALUES ($pid, $uid, 'contributor', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
                    """;
                add.Parameters.AddWithValue("$pid", projectId);
                add.Parameters.AddWithValue("$uid", userId);
                await add.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        using (var upd = connection.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = "UPDATE projects SET visibility = $vis, updated_at = strftime('%Y-%m-%dT%H:%M:%fZ', 'now') WHERE project_id = $pid";
            upd.Parameters.AddWithValue("$vis", VisibilityToDb(visibility));
            upd.Parameters.AddWithValue("$pid", projectId);
            await upd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return (await GetAsync(projectId, ct).ConfigureAwait(false))!;
    }

    public async Task<bool> AppointLeadAsync(string projectId, string userId, CancellationToken ct = default)
    {
        var project = await GetAsync(projectId, ct).ConfigureAwait(false);
        if (project is null || !await _workspaceService.IsMemberAsync(project.WorkspaceId, userId, ct).ConfigureAwait(false))
            return false;

        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO project_members (project_id, user_id, role, joined_at)
            VALUES ($pid, $uid, 'lead', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
            ON CONFLICT(project_id, user_id) DO UPDATE SET role = 'lead'
            """;
        cmd.Parameters.AddWithValue("$pid", projectId);
        cmd.Parameters.AddWithValue("$uid", userId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return true;
    }

    // ── Config ─────────────────────────────────────────────────────────────

    public async Task<IReadOnlyDictionary<string, string>> GetConfigAsync(string projectId, CancellationToken ct = default)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT key, value FROM project_config WHERE project_id = $pid";
        cmd.Parameters.AddWithValue("$pid", projectId);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var results = new Dictionary<string, string>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            results[reader.GetString(0)] = reader.GetString(1);
        return results;
    }

    public async Task<IReadOnlyDictionary<string, string>> GetResolvedConfigAsync(string projectId, CancellationToken ct = default)
    {
        var project = await GetAsync(projectId, ct).ConfigureAwait(false);
        if (project is null)
            return new Dictionary<string, string>();

        // Layer 3: global defaults from config table.
        var resolved = new Dictionary<string, string>();
        using var connection = _connectionFactory.CreateConnection();
        using var globalCmd = connection.CreateCommand();
        globalCmd.CommandText = "SELECT key, value FROM config WHERE scope = 'global'";
        using var globalReader = await globalCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await globalReader.ReadAsync(ct).ConfigureAwait(false))
            resolved[globalReader.GetString(0)] = globalReader.GetString(1);

        // Layer 2: workspace config overrides global.
        var wsConfig = await _workspaceService.GetConfigAsync(project.WorkspaceId, ct).ConfigureAwait(false);
        foreach (var (key, value) in wsConfig)
            resolved[key] = value;

        // Layer 1: project config overrides workspace.
        var projConfig = await GetConfigAsync(projectId, ct).ConfigureAwait(false);
        foreach (var (key, value) in projConfig)
            resolved[key] = value;

        return resolved;
    }

    public async Task SetConfigAsync(string projectId, IReadOnlyDictionary<string, string> values, CancellationToken ct = default)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        foreach (var (key, value) in values)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = (Microsoft.Data.Sqlite.SqliteTransaction)tx;
            cmd.CommandText = """
                INSERT INTO project_config (project_id, key, value)
                VALUES ($pid, $key, $val)
                ON CONFLICT(project_id, key) DO UPDATE SET value = $val
                """;
            cmd.Parameters.AddWithValue("$pid", projectId);
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$val", value);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    // ── Sessions ───────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<string>> ListSessionsAsync(string projectId, CancellationToken ct = default)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT session_id FROM sessions
            WHERE project_id = $pid
            ORDER BY started_at DESC
            """;
        cmd.Parameters.AddWithValue("$pid", projectId);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var results = new List<string>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            results.Add(reader.GetString(0));
        return results;
    }

    // ── Usage ──────────────────────────────────────────────────────────────

    public async Task<ProjectUsage> GetUsageAsync(string projectId, CancellationToken ct = default)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(SUM(input_tokens), 0),
                   COALESCE(SUM(output_tokens), 0),
                   COALESCE(SUM(cost_usd), 0.0),
                   COUNT(DISTINCT session_id)
            FROM token_usage WHERE project_id = $pid
            """;
        cmd.Parameters.AddWithValue("$pid", projectId);
        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return new ProjectUsage();

        return new ProjectUsage
        {
            TotalInputTokens = reader.GetInt64(0),
            TotalOutputTokens = reader.GetInt64(1),
            TotalCostUsd = reader.GetDouble(2),
            SessionCount = reader.GetInt32(3),
        };
    }

    // ── Memory ─────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<WorkspaceMemoryEntry>> GetMemoryAsync(string projectId, string? layer = null, string? viewerUserId = null, CancellationToken ct = default)
    {
        var project = await GetAsync(projectId, ct).ConfigureAwait(false);
        if (project is null)
            return [];

        // Merge: project-scoped memory + workspace-level memory (project_id IS NULL).
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        var sql = """
            SELECT memory_id, workspace_id, layer, content, confidence, project_id, created_at, updated_at, owner_user_id, is_private
            FROM workspace_memory
            WHERE workspace_id = $wid AND (project_id = $pid OR project_id IS NULL)
              AND (is_private = 0 OR owner_user_id = $uid)
            """;
        if (layer is not null)
            sql += " AND layer = $layer";
        sql += " ORDER BY updated_at DESC";
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$wid", project.WorkspaceId);
        cmd.Parameters.AddWithValue("$pid", projectId);
        // With no viewer this is NULL, which matches no owner, so no private entry is listed.
        cmd.Parameters.AddWithValue("$uid", (object?)viewerUserId ?? DBNull.Value);
        if (layer is not null)
            cmd.Parameters.AddWithValue("$layer", layer);

        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var results = new List<WorkspaceMemoryEntry>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            results.Add(new WorkspaceMemoryEntry
            {
                MemoryId = reader.GetString(0),
                WorkspaceId = reader.GetString(1),
                Layer = reader.GetString(2),
                Content = reader.GetString(3),
                Confidence = await reader.IsDBNullAsync(4, ct).ConfigureAwait(false) ? null : reader.GetDouble(4),
                ProjectId = await reader.IsDBNullAsync(5, ct).ConfigureAwait(false) ? null : reader.GetString(5),
                CreatedAt = ParseTs(reader.GetString(6)),
                UpdatedAt = ParseTs(reader.GetString(7)),
                OwnerUserId = reader.GetString(8),
                IsPrivate = reader.GetInt64(9) != 0,
            });
        }
        return results;
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static async Task<Project> ReadProjectAsync(Microsoft.Data.Sqlite.SqliteDataReader reader, CancellationToken ct) => new()
    {
        ProjectId = reader.GetString(0),
        WorkspaceId = reader.GetString(1),
        Name = reader.GetString(2),
        Slug = reader.GetString(3),
        Description = await reader.IsDBNullAsync(4, ct).ConfigureAwait(false) ? null : reader.GetString(4),
        CreatedAt = ParseTs(reader.GetString(5)),
        UpdatedAt = ParseTs(reader.GetString(6)),
        ArchivedAt = await reader.IsDBNullAsync(7, ct).ConfigureAwait(false) ? null : ParseTs(reader.GetString(7)),
        Visibility = VisibilityFromDb(reader.GetString(8)),
    };

    private static string VisibilityToDb(ProjectVisibility v) => v == ProjectVisibility.Private ? "private" : "team";

    private static ProjectVisibility VisibilityFromDb(string v) =>
        string.Equals(v, "private", StringComparison.OrdinalIgnoreCase) ? ProjectVisibility.Private : ProjectVisibility.Team;

    private static string Ts(DateTimeOffset dto) =>
        dto.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTs(string s) =>
        DateTimeOffset.Parse(s, CultureInfo.InvariantCulture);
}
