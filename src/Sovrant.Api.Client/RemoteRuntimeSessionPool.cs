using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.SignalR;
using Sovrant.Api.Routing;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Client.Remote;

/// <summary>
/// <see cref="IRuntimeSessionPool"/> that delegates to a remote Sovrant server via SignalR.
/// Each session gets a local <see cref="SemaphoreSlim"/> for client-side turn serialization
/// and a <see cref="RemoteConversationRuntime"/> that streams events from the server.
/// </summary>
public sealed class RemoteRuntimeSessionPool : IRuntimeSessionPool
{
    private readonly ConcurrentDictionary<string, RemoteSessionEntry> _pool = new(StringComparer.Ordinal);
    private readonly SignalRStreamingClient _signalR;

    private readonly IToolConfirmationHandler _person;
    private readonly RemoteFolderService _folders;

    public RemoteRuntimeSessionPool(SignalRStreamingClient signalR, IToolConfirmationHandler person, RemoteFolderService folders)
    {
        _signalR = signalR;
        _person = person;
        _folders = folders;
    }

    public int ActiveCount => _pool.Count;

    public Task<PooledSession> GetOrCreateAsync(
        string sessionId,
        ISmartRouter? scopedRouterOverride = null,
        string? ownerUserId = null,
        string? agentSystemPrompt = null,
        string? agentName = null,
        CancellationToken ct = default)
    {
        var key = ownerUserId is not null ? $"{sessionId}###{ownerUserId}" : sessionId;

        var entry = _pool.GetOrAdd(key, _ =>
        {
            // The app's own handler shows a question to the owner of the conversation it belongs to.
            var config = new SessionConfig { SessionId = sessionId, OwnerUserId = ownerUserId };
            return new RemoteSessionEntry(new RemoteConversationRuntime(_signalR, config, _person, _folders), config);
        });

        entry.Touch();
        return Task.FromResult(new PooledSession(entry.Runtime, entry.Lock, entry.Config));
    }

    public void Evict(string sessionId, string? ownerUserId = null)
    {
        var key = ownerUserId is not null ? $"{sessionId}###{ownerUserId}" : sessionId;
        _pool.TryRemove(key, out _);
    }

    public int EvictExpired(TimeSpan ttl, int maxSessions)
    {
        var now = DateTimeOffset.UtcNow;
        var evicted = 0;

        foreach (var (key, entry) in _pool)
        {
            if (now - entry.LastAccess > ttl && _pool.TryRemove(key, out _))
                evicted++;
        }

        return evicted;
    }

    public SessionConfig? TryGetConfig(string sessionId, string? ownerUserId = null)
    {
        var key = ownerUserId is not null ? $"{sessionId}###{ownerUserId}" : sessionId;
        return _pool.TryGetValue(key, out var entry) ? entry.Config : null;
    }

    // Remote pool has no server-side eviction guard; these are no-ops.
    public void BeginTurn(string sessionId, string? ownerUserId) { }
    public void EndTurn(string sessionId, string? ownerUserId) { }
    public IReadOnlyList<string> GetActiveTurnSessionIds() => [];

    private sealed class RemoteSessionEntry
    {
        public IConversationRuntime Runtime { get; }
        public SemaphoreSlim Lock { get; } = new(1, 1);
        public SessionConfig Config { get; }
        public DateTimeOffset LastAccess { get; private set; } = DateTimeOffset.UtcNow;

        public RemoteSessionEntry(IConversationRuntime runtime, SessionConfig config)
        {
            Runtime = runtime;
            Config = config;
        }

        public void Touch() => LastAccess = DateTimeOffset.UtcNow;
    }
}

/// <summary>
/// <see cref="IConversationRuntime"/> that streams events from a remote server via SignalR.
/// </summary>
public sealed class RemoteConversationRuntime : IConversationRuntime
{
    private readonly SignalRStreamingClient _signalR;
    private readonly SessionConfig _config;
    private PermissionMode? _sentMode;

    private readonly IToolConfirmationHandler _person;
    private readonly RemoteFolderService _folders;

    public RemoteConversationRuntime(SignalRStreamingClient signalR, SessionConfig config, IToolConfirmationHandler person, RemoteFolderService folders)
    {
        _signalR = signalR;
        _config = config;
        _person = person;
        _folders = folders;
    }

    public string SessionId => _config.SessionId!;

    public async IAsyncEnumerable<RuntimeEvent> RunTurnAsync(
        string userMessage,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // Cancelled when the turn ends for any reason, so no card stays open for a turn that is over.
        using var turn = CancellationTokenSource.CreateLinkedTokenSource(ct);
        List<Task<bool>> answers = [];
        try
        {
            // Only a change is sent, so plan mode, which the server switches itself, is not undone by the next message.
            var mode = _config.PermissionMode == _sentMode ? null : _config.PermissionMode;
            _sentMode = _config.PermissionMode;
            await foreach (var dto in _signalR.StreamTurnAsync(SessionId, userMessage, mode, Sovrant.Runtime.ChatFiles.TurnFiles.Current, ct))
            {
                if (dto is { Type: RuntimeEventDto.ApprovalRequested, Approval: { } question })
                {
                    // Not awaited: other work in this turn keeps streaming while the person decides.
                    answers.Add(AnswerAsync(question, turn.Token));
                    continue;
                }

                if (dto.ToEvent() is { } ev)
                    yield return ev;
                if (dto.Type == "tool_result" && answers.RemoveAll(a => a is { IsCompletedSuccessfully: true, Result: true }) > 0)
                    _folders.NotifyChanged(); // The server added the folder before it ran the tool.
            }
        }
        finally
        {
            await turn.CancelAsync();
            await Task.WhenAll(answers);
        }
    }

    /// <summary>Asks the person and sends the answer. Returns whether a folder was allowed.</summary>
    private async Task<bool> AnswerAsync(ApprovalQuestion question, CancellationToken ct)
    {
        try
        {
            ApprovalAnswer answer;
            if (question.Folder is { } folder)
            {
                var chosen = await _person.RequestFolderAsync(folder, ct);
                answer = new(chosen.Choice == FolderChoice.Decline ? ConfirmationDecision.Deny : ConfirmationDecision.AllowOnce, chosen);
            }
            else if (question.Plan is { } plan)
            {
                var chosen = await _person.RequestPlanAsync(plan, ct) ?? PlanAnswer.Declined;
                answer = new(chosen.Approved ? ConfirmationDecision.AllowOnce : ConfirmationDecision.Deny, Plan: chosen);
            }
            else
            {
                var input = question.Input ?? default;
                answer = new(question.Command is { } command
                    ? await _person.RequestCommandAsync(question.ToolName, input, command, ct)
                    : await _person.RequestConfirmationAsync(question.ToolName, input, ct));
            }

            await _signalR.AnswerAsync(question.QuestionId, answer, ct);
            return answer.Folder is { Choice: not FolderChoice.Decline };
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or HubException)
        {
            return false; // The turn ended or the connection closed; the server refuses what was still open.
        }
    }

    public Task InitializeSessionAsync(string? sessionId, string? ownerUserId = null, CancellationToken ct = default)
    {
        // Session initialization happens server-side.
        return Task.CompletedTask;
    }

    public void Reset()
    {
        // No-op in remote mode — the server manages session state.
    }
}
