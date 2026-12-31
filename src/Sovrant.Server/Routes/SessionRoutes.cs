using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Conversation.Engines;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Session;
using Sovrant.Server.Auth;
using Sovrant.Server.ServerConfig;

namespace Sovrant.Server.Routes;

/// <summary>
/// Registers session management endpoints.
///
/// <para>All endpoints scope reads and deletes to the authenticated user's owned
/// sessions. Admin callers (<c>users.role = 'admin'</c>) see the full set without
/// a filter.</para>
/// </summary>
internal static class SessionRoutes
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/v1/sessions", ListSessions);
        app.MapGet("/v1/sessions/active", GetActiveSessions);
        app.MapGet("/v1/sessions/{id}", GetSession);
        app.MapPatch("/v1/sessions/{id}", UpdateSession);
        app.MapDelete("/v1/sessions/{id}", DeleteSession);
        app.MapPut("/v1/sessions/{id}/config", PutSessionConfig);
        app.MapGet("/v1/sessions/{id}/config", GetSessionConfig);
        app.MapGet("/v1/sessions/{id}/export", ExportSession);
        app.MapGet("/v1/sessions/{id}/versions", GetVersions);
        app.MapPost("/v1/sessions/{id}/versions", ChangeVersion);
    }

    /// <summary>
    /// Returns the ownership filter to apply. Admins return null (no filter);
    /// regular users return their user id.
    /// </summary>
    private static string? OwnerFilter(HttpContext ctx) =>
        ctx.IsAdmin() ? null : ctx.GetUserId();

    private static async Task<IResult> GetActiveSessions(
        HttpContext ctx,
        IRuntimeSessionPool pool,
        ISessionStore store,
        CancellationToken ct)
    {
        var ids = pool.GetActiveTurnSessionIds();
        if (ctx.IsAdmin())
            return Results.Ok(new { activeSessions = ids, count = ids.Count });

        // A non-admin only sees their own active sessions, not every user's.
        var me = ctx.GetUserId();
        if (me is null)
            return Results.Ok(new { activeSessions = Array.Empty<string>(), count = 0 });

        var mine = new List<string>();
        foreach (var id in ids)
        {
            var owner = await store.GetOwnerAsync(IRuntimeSessionPool.PersistenceId(id), ct).ConfigureAwait(false);
            if (owner is not null && string.Equals(owner, me, StringComparison.Ordinal))
                mine.Add(id);
        }
        return Results.Ok(new { activeSessions = mine, count = mine.Count });
    }

    private static async Task<IResult> ListSessions(
        HttpContext ctx,
        ISessionStore store,
        ISessionLinkResolver linkResolver,
        CancellationToken ct)
    {
        var query = ctx.Request.Query["q"].FirstOrDefault();
        // An admin sees everyone's, unless only their own are asked for.
        var owner = string.Equals(ctx.Request.Query["mine"].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase) ? ctx.GetUserId() : OwnerFilter(ctx);

        // If a search query is provided, use FTS5 full-text search.
        if (!string.IsNullOrWhiteSpace(query))
        {
            var searchResults = await store.SearchAsync(query, owner, ct: ct).ConfigureAwait(false);
            return Results.Ok(new { sessions = searchResults });
        }

        // Phase 133 — each row carries its folder and its derived link labels, so
        // remote-mode sidebars render the same folder tree as embedded mode.
        var listed = await store.ListWithTitlesAsync(owner, ct).ConfigureAwait(false);
        var visible = listed.Where(s => !SessionLabels.IsSystemSession(s.SessionId)).ToList();
        var labelled = await linkResolver.WithLabelsAsync(visible, ct).ConfigureAwait(false);
        var items = labelled.Select(SessionSummaryDto.From).ToList();
        return Results.Ok(new { sessions = items });
    }

    private static async Task<IResult> GetSession(
        string id,
        HttpContext ctx,
        ISessionStore store,
        IRuntimeSessionPool pool,
        CancellationToken ct,
        bool work = false)
    {
        if (!InputValidation.IsValidSessionId(id))
            return Results.BadRequest(new { error = "Invalid session ID format." });

        var entries = await store.LoadAsync(id, OwnerFilter(ctx), ct).ConfigureAwait(false);
        if (entries.Count == 0)
            return Results.NotFound(new { error = $"Session '{id}' not found." });

        // Single pass over entries: build message DTOs and accumulate totals
        // in one iteration instead of two LINQ passes plus two Sum() scans.
        var messages = new List<SessionMessageDto>(entries.Count);
        long fallbackInput = 0;
        long fallbackOutput = 0;
        foreach (var e in entries)
        {
            fallbackInput += e.InputTokens;
            fallbackOutput += e.OutputTokens;
            if (e.Role is "user" or "assistant" || (work && e.Role == "tool_result"))
            {
                messages.Add(new SessionMessageDto
                {
                    Id = e.Id,
                    Model = e.Model,
                    ToolName = e.ToolName,
                    IsError = e.IsError,
                    Role = e.Role,
                    Content = e.Content,
                    Timestamp = e.Timestamp,
                    InputTokens = e.InputTokens,
                    OutputTokens = e.OutputTokens,
                });
            }
        }

        // Enrich with live session config if the session is active in memory.
        var sessionConfig = pool.TryGetConfig(id, ctx.GetUserId());
        var totalInput = sessionConfig?.TotalInputTokens ?? fallbackInput;
        var totalOutput = sessionConfig?.TotalOutputTokens ?? fallbackOutput;

        return Results.Ok(new SessionDetailDto
        {
            SessionId = id,
            Messages = messages,
            TotalInputTokens = totalInput,
            TotalOutputTokens = totalOutput,
            Engine = await store.GetEngineAsync(id, ct).ConfigureAwait(false),
            AgentName = await store.GetAgentNameAsync(id, ct).ConfigureAwait(false),
        });
    }

    /// <summary>Changes the caller's own conversation: its title, its engine, or the agent of a new one.</summary>
    private static async Task<IResult> UpdateSession(
        string id,
        SessionUpdateRequest req,
        HttpContext ctx,
        ISessionStore store,
        IRuntimeSessionPool pool,
        IAgentProfiles agents,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!InputValidation.IsValidSessionId(id))
            return Results.BadRequest(new { error = "Invalid session ID format." });
        // Only an admin chooses another engine; a conversation can always go back to Sovrant's own.
        if (req.Engine is not (null or AgentEngines.Sovrant))
            return Results.BadRequest(new { error = $"engine can only be '{AgentEngines.Sovrant}'." });
        if (req.AgentName is not null && agents.Find(req.AgentName) is null)
            return Results.BadRequest(new { error = $"Agent '{req.AgentName}' not found." });
        if ((req.Engine is null && req.AgentName is null && string.IsNullOrWhiteSpace(req.Title)) || req.Title?.Length > 200)
            return Results.BadRequest(new { error = "title must be 1 to 200 characters." });
        // A conversation can get its title before its first message, so it may not exist yet.
        if (ctx.GetUserId() is not { } me || (await store.GetOwnerAsync(id, ct).ConfigureAwait(false) ?? me) != me)
            return Results.NotFound(new { error = $"Session '{id}' not found." });
        if (req.AgentName is not null
            && req.AgentName != await store.GetAgentNameAsync(id, ct).ConfigureAwait(false)
            && (await store.LoadAsync(id, me, ct).ConfigureAwait(false)).Count > 0)
            return Results.Conflict(new { error = "An agent is chosen before the first message." });

        if (req.AgentName is not null)
        {
            await store.SetAgentNameAsync(id, req.AgentName, me, ct).ConfigureAwait(false);
            if (pool.TryGetConfig(id, me) is { } live && live.AgentName != req.AgentName)
                pool.Evict(id, me); // an earlier turn that failed left a plain chat in memory
        }
        if (!string.IsNullOrWhiteSpace(req.Title))
            await store.SetTitleAsync(id, req.Title.Trim(), me, ct).ConfigureAwait(false);
        if (req.Engine is not null)
            await store.SetEngineAsync(id, req.Engine, me, ct).ConfigureAwait(false);
        return Results.Ok(new { updated = true });
    }

    private static async Task<IResult> DeleteSession(
        string id,
        HttpContext ctx,
        ISessionStore store,
        IRuntimeSessionPool pool,
        CancellationToken ct)
    {
        if (!InputValidation.IsValidSessionId(id))
            return Results.BadRequest(new { error = "Invalid session ID format." });

        // Route through the store so ownership is checked in one place
        // (Phase 38). Previously this handler deleted the JSONL file
        // directly, bypassing the ownership column entirely.
        var deleted = await store.DeleteAsync(id, OwnerFilter(ctx), ct).ConfigureAwait(false);
        if (!deleted)
            return Results.NotFound(new { error = $"Session '{id}' not found." });

        // Also drop the in-memory runtime so a subsequent request doesn't
        // resurrect stale history from the pool. Admins evict across all
        // pool partitions for this session id.
        pool.Evict(id, OwnerFilter(ctx));

        return Results.Ok(new { deleted = id });
    }

    private static async Task<IResult> GetSessionConfig(
        string id,
        HttpContext ctx,
        ISessionStore store,
        IRuntimeSessionPool pool,
        MutableServerConfig serverConfig,
        CancellationToken ct)
    {
        if (!InputValidation.IsValidSessionId(id))
            return Results.BadRequest(new { error = "Invalid session ID format." });

        // Ownership pre-flight so non-owners get a consistent 404 rather than
        // leaking whether a session id is live in the pool.
        if (!await CallerOwnsAsync(ctx, store, id, ct).ConfigureAwait(false))
            return Results.NotFound(new { error = $"Session '{id}' is not active in the pool." });

        var sessionConfig = pool.TryGetConfig(id, ctx.GetUserId());
        if (sessionConfig is null)
            return Results.NotFound(new { error = $"Session '{id}' is not active in the pool." });

        return Results.Ok(new SessionConfigDto
        {
            Model = sessionConfig.Model ?? serverConfig.Model,
            PermissionMode = (sessionConfig.PermissionMode ?? serverConfig.PermissionMode)
                .ToString().ToLowerInvariant(),
            IsOverridden = sessionConfig.Model is not null || sessionConfig.PermissionMode is not null,
        });
    }

    private static async Task<IResult> PutSessionConfig(
        string id,
        SessionConfigUpdateRequest req,
        HttpContext ctx,
        ISessionStore store,
        IRuntimeSessionPool pool,
        MutableServerConfig serverConfig,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);

        if (!InputValidation.IsValidSessionId(id))
            return Results.BadRequest(new { error = "Invalid session ID format." });

        if (!await CallerOwnsAsync(ctx, store, id, ct).ConfigureAwait(false))
            return Results.NotFound(new { error = $"Session '{id}' is not active in the pool." });

        var sessionConfig = pool.TryGetConfig(id, ctx.GetUserId());
        if (sessionConfig is null)
            return Results.NotFound(new { error = $"Session '{id}' is not active in the pool." });

        PermissionMode? mode = Enum.TryParse<PermissionMode>(req.PermissionMode, ignoreCase: true, out var pm) ? pm : null;
        if (mode is { } asked && !ctx.CanUsePermissionMode(asked, serverConfig.PermissionMode))
            return Results.Json(new { error = "Only an admin can turn off approval prompts." }, statusCode: StatusCodes.Status403Forbidden);

        if (req.Model is not null)
        {
            if (!InputValidation.IsValidModelName(req.Model))
                return Results.BadRequest(new { error = "Invalid model name." });
            sessionConfig.Model = sessionConfig.RequestedModel = req.Model;
        }

        if (mode is not null)
            sessionConfig.PermissionMode = mode;

        return Results.Ok(new { updated = true });
    }

    /// <summary>Phase 152 — the versions of the messages on screen, for the caller's own conversation.</summary>
    private static async Task<IResult> GetVersions(string id, HttpContext ctx, ISessionStore store, CancellationToken ct)
    {
        if (!InputValidation.IsValidSessionId(id))
            return Results.BadRequest(new { error = "Invalid session ID format." });

        return Results.Ok(await store.GetVersionsAsync(id, OwnerFilter(ctx), ct).ConfigureAwait(false));
    }

    /// <summary>Phase 152 — starts a new version of a message ("start"), or puts one on screen ("show").</summary>
    private static async Task<IResult> ChangeVersion(
        string id,
        VersionChangeRequest req,
        HttpContext ctx,
        ISessionStore store,
        IRuntimeSessionPool pool,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!InputValidation.IsValidSessionId(id))
            return Results.BadRequest(new { error = "Invalid session ID format." });
        if (string.IsNullOrEmpty(req.EntryId) || req.Action is not ("start" or "show"))
            return Results.BadRequest(new { error = "entry_id and action (start or show) are required." });

        var changed = req.Action == "start"
            ? await store.StartVersionAsync(id, req.EntryId, OwnerFilter(ctx), ct).ConfigureAwait(false)
            : await store.ShowVersionAsync(id, req.EntryId, OwnerFilter(ctx), ct).ConfigureAwait(false);
        if (!changed)
            return Results.NotFound(new { error = "That message is not in this conversation." });

        // The model must see the version on screen.
        await pool.ReloadAsync(id, OwnerFilter(ctx), ct).ConfigureAwait(false);
        return Results.Ok(new { changed = true });
    }

    private static async Task<IResult> ExportSession(
        string id,
        HttpContext ctx,
        ISessionStore store,
        CancellationToken ct)
    {
        if (!InputValidation.IsValidSessionId(id))
            return Results.BadRequest(new { error = "Invalid session ID format." });

        var entries = await store.LoadAsync(id, OwnerFilter(ctx), ct).ConfigureAwait(false);
        if (entries.Count == 0)
            return Results.NotFound(new { error = $"Session '{id}' not found." });

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"# Session: {id}").AppendLine();
        sb.AppendLine();

        foreach (var entry in entries)
        {
            var ts = entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

            switch (entry.Role)
            {
                case "user":
                    sb.Append(CultureInfo.InvariantCulture, $"## User ({ts})").AppendLine();
                    sb.AppendLine();
                    sb.AppendLine(entry.Content);
                    sb.AppendLine();
                    break;

                case "assistant":
                    sb.Append(CultureInfo.InvariantCulture, $"## Assistant ({ts})").AppendLine();
                    if (entry.Model is not null)
                        sb.Append(CultureInfo.InvariantCulture, $"*Model: {entry.Model}*").AppendLine();
                    sb.AppendLine();
                    sb.AppendLine(entry.Content);
                    if (entry.InputTokens > 0 || entry.OutputTokens > 0)
                    {
                        sb.AppendLine();
                        sb.Append(CultureInfo.InvariantCulture,
                            $"> Tokens: {entry.InputTokens} input, {entry.OutputTokens} output").AppendLine();
                    }
                    sb.AppendLine();
                    break;

                case "tool_use":
                    sb.Append(CultureInfo.InvariantCulture,
                        $"### Tool: {entry.ToolName ?? "unknown"} ({ts})").AppendLine();
                    sb.AppendLine();
                    sb.AppendLine("```");
                    sb.AppendLine(entry.Content);
                    sb.AppendLine("```");
                    sb.AppendLine();
                    break;

                case "tool_result":
                    var errorTag = entry.IsError ? " [ERROR]" : "";
                    sb.Append(CultureInfo.InvariantCulture,
                        $"### Result: {entry.ToolName ?? "unknown"}{errorTag}").AppendLine();
                    sb.AppendLine();
                    sb.AppendLine("```");
                    // Truncate long tool results to keep export readable.
                    var content = entry.Content.Length > 2000
                        ? string.Concat(entry.Content.AsSpan(0, 2000), "... (truncated)")
                        : entry.Content;
                    sb.AppendLine(content);
                    sb.AppendLine("```");
                    sb.AppendLine();
                    break;

                case Sovrant.Runtime.Conversation.ConversationCompaction.EntryRole:
                    sb.Append(CultureInfo.InvariantCulture, $"### Earlier messages summarised ({ts})").AppendLine();
                    sb.AppendLine();
                    sb.AppendLine(Sovrant.Runtime.Conversation.ConversationCompaction.DisplayText(entry.Content));
                    sb.AppendLine();
                    break;

                default:
                    // system, compaction, etc. — include as a note
                    sb.Append(CultureInfo.InvariantCulture,
                        $"### {entry.Role} ({ts})").AppendLine();
                    sb.AppendLine();
                    sb.AppendLine(entry.Content);
                    sb.AppendLine();
                    break;
            }
        }

        return Results.Text(sb.ToString(), "text/markdown; charset=utf-8");
    }

    private static async Task<bool> CallerOwnsAsync(
        HttpContext ctx,
        ISessionStore store,
        string sessionId,
        CancellationToken ct)
    {
        if (ctx.IsAdmin())
            return true;

        var me = ctx.GetUserId();
        if (me is null)
            return false;

        var owner = await store.GetOwnerAsync(sessionId, ct).ConfigureAwait(false);
        return owner is not null && string.Equals(owner, me, StringComparison.Ordinal);
    }
}

internal sealed class SessionConfigDto
{
    [JsonPropertyName("model")]
    public string Model { get; init; } = string.Empty;

    [JsonPropertyName("permission_mode")]
    public string PermissionMode { get; init; } = string.Empty;

    [JsonPropertyName("is_overridden")]
    public bool IsOverridden { get; init; }
}

internal sealed class SessionConfigUpdateRequest
{
    [JsonPropertyName("model")]
    public string? Model { get; init; }

    [JsonPropertyName("permission_mode")]
    public string? PermissionMode { get; init; }
}

internal sealed record VersionChangeRequest(
    [property: JsonPropertyName("entry_id")] string? EntryId,
    [property: JsonPropertyName("action")] string? Action);

internal sealed record SessionUpdateRequest(
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("engine")] string? Engine,
    [property: JsonPropertyName("agent_name")] string? AgentName);

internal sealed class SessionDetailDto
{
    [JsonPropertyName("session_id")]
    public string SessionId { get; init; } = string.Empty;

    [JsonPropertyName("messages")]
    public IReadOnlyList<SessionMessageDto> Messages { get; init; } = [];

    [JsonPropertyName("total_input_tokens")]
    public long TotalInputTokens { get; init; }

    [JsonPropertyName("total_output_tokens")]
    public long TotalOutputTokens { get; init; }

    /// <summary>The engine the conversation runs on, or null when none was saved, which means Sovrant's own.</summary>
    [JsonPropertyName("engine")]
    public string? Engine { get; init; }

    /// <summary>The agent the conversation is with, or null for a plain chat.</summary>
    [JsonPropertyName("agent_name")]
    public string? AgentName { get; init; }
}

internal sealed class SessionSummaryDto
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    // Phase 133 — additive fields. `session_id` duplicates `id` because the
    // .NET remote client and the SDK's newer callers read it under that name.
    [JsonPropertyName("session_id")]
    public string SessionId { get; init; } = string.Empty;

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; init; } = string.Empty;

    [JsonPropertyName("folder_id")]
    public string? FolderId { get; init; }

    /// <summary>Phase 149 — the project the conversation lives in; null for "No project".</summary>
    [JsonPropertyName("project_id")]
    public string? ProjectId { get; init; }

    [JsonPropertyName("agent_name")]
    public string? AgentName { get; init; }

    /// <summary>Phase 154 — chat | agent | team | swarm | workflow | webhook.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = SessionKind.Chat;

    /// <summary>Phase 154 — running | waiting | done | failed | cancelled for a run conversation; null otherwise.</summary>
    [JsonPropertyName("run_status")]
    public string? RunStatus { get; init; }

    [JsonPropertyName("is_private")]
    public bool IsPrivate { get; init; }

    [JsonPropertyName("owner_user_id")]
    public string? OwnerUserId { get; init; }

    [JsonPropertyName("labels")]
    public IReadOnlyList<SessionLabelDto> Labels { get; init; } = [];

    public static SessionSummaryDto From(SessionListItem s) => new()
    {
        Id = s.SessionId,
        SessionId = s.SessionId,
        Title = s.Title,
        UpdatedAt = s.UpdatedAt.ToString("o", CultureInfo.InvariantCulture),
        FolderId = s.FolderId,
        ProjectId = s.ProjectId,
        AgentName = s.AgentName,
        Kind = s.Kind,
        RunStatus = s.RunStatus,
        IsPrivate = s.IsPrivate,
        OwnerUserId = s.OwnerUserId,
        Labels = (s.Labels ?? []).Select(l => new SessionLabelDto { Text = l.Text, IsActive = l.IsActive }).ToList(),
    };
}

internal sealed class SessionLabelDto
{
    [JsonPropertyName("text")]
    public string Text { get; init; } = string.Empty;

    [JsonPropertyName("is_active")]
    public bool IsActive { get; init; }
}

internal sealed class SessionMessageDto
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("model")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; init; }

    [JsonPropertyName("tool_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ToolName { get; init; }

    [JsonPropertyName("is_error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsError { get; init; }

    [JsonPropertyName("role")]
    public string Role { get; init; } = string.Empty;

    [JsonPropertyName("content")]
    public string Content { get; init; } = string.Empty;

    [JsonPropertyName("timestamp")]
    public DateTimeOffset Timestamp { get; init; }

    [JsonPropertyName("input_tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int InputTokens { get; init; }

    [JsonPropertyName("output_tokens")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int OutputTokens { get; init; }
}
