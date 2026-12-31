using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Sovrant.Runtime.ChatFiles;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Session;
using Sovrant.Server.Auth;
using Sovrant.Server.Middleware;
using Sovrant.Server.Routes;
using Sovrant.Server.ServerConfig;

namespace Sovrant.Server.Hubs;

/// <summary>
/// SignalR hub for real-time chat streaming. Supports full-duplex communication
/// including tool confirmation round-trips that SSE cannot provide.
/// <para>Authentication via <c>?access_token=</c> query string (standard SignalR
/// pattern for WebSocket transport).</para>
/// </summary>
internal sealed class ChatHub : Hub
{
    private readonly IRuntimeSessionPool _sessionPool;
    private readonly ILogger<ChatHub> _logger;

    private readonly ISessionStore _sessions;
    private readonly HubApprovals _approvals;
    private readonly MutableServerConfig _serverConfig;
    private readonly TurnModel _turnModel;
    private readonly IChatFiles _chatFiles;

    public ChatHub(IRuntimeSessionPool sessionPool, ISessionStore sessions, HubApprovals approvals, MutableServerConfig serverConfig, TurnModel turnModel, IChatFiles chatFiles, ILogger<ChatHub> logger)
    {
        _chatFiles = chatFiles;
        _serverConfig = serverConfig;
        _turnModel = turnModel;
        _sessionPool = sessionPool;
        _sessions = sessions;
        _approvals = approvals;
        _logger = logger;
    }

    /// <summary>
    /// Streams a conversation turn. The client receives <see cref="RuntimeEventDto"/>
    /// instances as they are produced by the runtime. Anything that needs approval is refused.
    /// </summary>
    public IAsyncEnumerable<RuntimeEventDto> StreamTurn(string sessionId, string userMessage, CancellationToken ct) =>
        RunAsync(sessionId, userMessage, canAnswer: false, null, null, ct);

    /// <summary>
    /// Streams a conversation turn to a client that can put questions to the person (Phase 161). They arrive
    /// between the events as <see cref="RuntimeEventDto.ApprovalRequested"/>, and the turn waits for
    /// <see cref="AnswerApproval"/>, <see cref="ConfirmTool"/> or <see cref="DenyTool"/>.
    /// </summary>
    /// <param name="sessionId">The conversation.</param>
    /// <param name="userMessage">What the person wrote.</param>
    /// <param name="permissionMode">The person's permission mode for this conversation from now on, or null to leave it.</param>
    /// <param name="ct">Stops the turn.</param>
    public IAsyncEnumerable<RuntimeEventDto> StreamTurnWithApprovals(
        string sessionId, string userMessage, PermissionMode? permissionMode, CancellationToken ct) =>
        RunAsync(sessionId, userMessage, canAnswer: true, permissionMode, null, ct);

    /// <summary>
    /// <see cref="StreamTurnWithApprovals"/> for a message with attached files (Phase 146 step 2), added first with
    /// <c>POST /v1/sessions/{id}/files</c>.
    /// </summary>
    public IAsyncEnumerable<RuntimeEventDto> StreamTurnWithFiles(
        string sessionId, string userMessage, PermissionMode? permissionMode, string[] files, CancellationToken ct) =>
        RunAsync(sessionId, userMessage, canAnswer: true, permissionMode, files, ct);

    private async IAsyncEnumerable<RuntimeEventDto> RunAsync(
        string sessionId, string userMessage, bool canAnswer, PermissionMode? permissionMode, string[]? files,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(userMessage))
        {
            yield return Error("sessionId and userMessage are required.");
            yield break;
        }

        // Who is asking, set by BearerTokenMiddleware when the connection was made.
        var http = Context.GetHttpContext();
        var userId = http?.GetUserId();
        if (http is null || !http.IsAdmin())
        {
            // The same answer as the REST route: someone else's conversation does not exist.
            var owner = await _sessions.GetOwnerAsync(sessionId, ct);
            if (owner is not null && !string.Equals(owner, userId, StringComparison.Ordinal))
            {
                yield return Error($"Session '{sessionId}' not found.");
                yield break;
            }
        }

        // The same rule as the REST route.
        if (permissionMode is { } asked && (http is null || !http.CanUsePermissionMode(asked, _serverConfig.PermissionMode)))
        {
            yield return Error("Only an admin can turn off approval prompts.");
            yield break;
        }

        if (http is not null && await ChatFileRoutes.CheckMessageFilesAsync(http, sessionId, files, _chatFiles, _sessions, ct) is { } fileProblem)
        {
            yield return Error(fileProblem);
            yield break;
        }

        PooledSession? pooled = null;
        try
        {
            pooled = await _sessionPool.GetOrCreateAsync(sessionId, ownerUserId: userId, ct: ct);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Failed to get/create session {SessionId}", sessionId);
        }

        if (pooled is null)
        {
            yield return Error("Failed to create session.");
            yield break;
        }

        if (permissionMode is { } mode && Enum.IsDefined(mode))
            pooled.Config.PermissionMode = mode;

        // The turn runs on its own so that a question can be sent while the runtime waits for the answer.
        var events = Channel.CreateUnbounded<RuntimeEventDto>(new() { SingleReader = true });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var turn = RunTurnAsync(pooled, userMessage, files, userId, http?.GetRole(), canAnswer ? Context.ConnectionId : null,
            token => http is null ? Task.FromResult<string?>(null)
                : _turnModel.ApplyAsync(http, pooled.Config, sessionId, requested: null, fromApp: true, token),
            events.Writer, stop.Token);
        try
        {
            await foreach (var ev in events.Reader.ReadAllAsync(ct))
                yield return ev;
        }
        finally
        {
            await stop.CancelAsync(); // Nobody reads any more, for example when the client stopped the turn.
            await turn;
        }
    }

    /// <summary>Runs one turn and completes <paramref name="events"/>, also when the turn fails.</summary>
    private static async Task RunTurnAsync(
        PooledSession pooled, string userMessage, string[]? files, string? userId, string? role, string? askOn,
        Func<CancellationToken, Task<string?>> setModel, ChannelWriter<RuntimeEventDto> events, CancellationToken ct)
    {
        Exception? failure = null;
        try
        {
            await pooled.Lock.WaitAsync(ct);
            try
            {
                if (await setModel(ct) is { } problem)
                {
                    events.TryWrite(Error(problem));
                }
                else
                {
                    using var asUser = userId is null ? null : AmbientPrincipal.Push(userId, role ?? "user");
                    using var session = SessionContext.Push(pooled.Config);
                    using var attached = TurnFiles.Begin(files);
                    using var questions = askOn is null ? null : HubApprovals.BeginTurn(
                        askOn, q => events.TryWrite(new() { Type = RuntimeEventDto.ApprovalRequested, ToolName = q.ToolName, Approval = q }), ct);
                    await foreach (var ev in pooled.Runtime.RunTurnAsync(userMessage, ct))
                        events.TryWrite(RuntimeEventDto.FromEvent(ev));
                }
            }
            finally
            {
                pooled.Lock.Release();
            }
        }
#pragma warning disable CA1031 // Handed to the reader, which rethrows it.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            failure = ex;
        }

        events.TryComplete(failure);
    }

    private static RuntimeEventDto Error(string message) => new() { Type = "runtime_error", Message = message };

    /// <summary>Answers a question that arrived as <see cref="RuntimeEventDto.ApprovalRequested"/>.</summary>
    public void AnswerApproval(string questionId, ApprovalAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(questionId);
        _approvals.Answer(Context.ConnectionId, questionId, answer ?? ApprovalAnswer.Denied);
    }

    /// <summary>Allows a pending question once.</summary>
    public void ConfirmTool(string toolUseId) => AnswerApproval(toolUseId, new(ConfirmationDecision.AllowOnce));

    /// <summary>Refuses a pending question.</summary>
    public void DenyTool(string toolUseId) => AnswerApproval(toolUseId, ApprovalAnswer.Denied);

    /// <summary>Cancels the in-progress turn for the specified session.</summary>
    public void CancelTurn(string sessionId)
    {
        _logger.LogInformation("Client requested turn cancellation for session {SessionId}", sessionId);
        // Cancellation is handled via the CancellationToken passed to StreamTurn —
        // the client disconnecting or calling this triggers cooperative cancellation
        // through the hub's connection abort.
        Context.Abort();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        _approvals.Close(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
