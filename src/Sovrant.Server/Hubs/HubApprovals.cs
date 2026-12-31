using System.Collections.Concurrent;
using System.Text.Json;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Server.Hubs;

/// <summary>
/// Asks the person at the other end of a hub connection (Phase 161). A question goes only into the turn that
/// raised it, so nobody else sees it. Work without such a turn (REST, webhooks, schedules) is refused, as before.
/// </summary>
internal sealed class HubApprovals : IToolConfirmationHandler
{
    private static readonly AsyncLocal<Turn?> s_turn = new();
    private readonly ConcurrentDictionary<(string ConnectionId, string QuestionId), TaskCompletionSource<ApprovalAnswer>> _open = new();

    /// <summary>Sends this turn's questions to <paramref name="ask"/> until the result is disposed or the turn is stopped.</summary>
    internal static IDisposable BeginTurn(string connectionId, Func<ApprovalQuestion, bool> ask, CancellationToken ct)
    {
        var turn = new Turn(connectionId, ask, ct);
        s_turn.Value = turn;
        return turn;
    }

    /// <summary>Settles a question. Only the connection that was asked can answer; anything else is ignored.</summary>
    internal void Answer(string connectionId, string questionId, ApprovalAnswer answer)
    {
        if (_open.TryRemove((connectionId, questionId), out var waiting))
            waiting.TrySetResult(answer);
    }

    /// <summary>Refuses everything a connection was still asked, because it closed.</summary>
    internal void Close(string connectionId)
    {
        foreach (var key in _open.Keys.Where(k => k.ConnectionId == connectionId))
            Answer(connectionId, key.QuestionId, ApprovalAnswer.Denied);
    }

    public async Task<ConfirmationDecision> RequestConfirmationAsync(string toolName, JsonElement input, CancellationToken ct) =>
        (await AskAsync(toolName, input, null, null, ct).ConfigureAwait(false)).Decision;

    public async Task<ConfirmationDecision> RequestCommandAsync(string toolName, JsonElement input, CommandApprovalOptions options, CancellationToken ct) =>
        (await AskAsync(toolName, input, options, null, ct).ConfigureAwait(false)).Decision;

    public async Task<FolderAnswer> RequestFolderAsync(FolderRequest request, CancellationToken ct) =>
        (await AskAsync("Folder on disk", null, null, request, ct).ConfigureAwait(false)).Folder is { } answer && Enum.IsDefined(answer.Choice)
            ? answer
            : FolderAnswer.Declined;

    public async Task<PlanAnswer?> RequestPlanAsync(PlanRequest request, CancellationToken ct) =>
        s_turn.Value is not { IsOpen: true } ? null
        : (await AskAsync(PlanCardText.Title, null, null, null, ct, request).ConfigureAwait(false)).Plan ?? PlanAnswer.Declined;

    private async Task<ApprovalAnswer> AskAsync(
        string toolName, JsonElement? input, CommandApprovalOptions? command, FolderRequest? folder, CancellationToken ct, PlanRequest? plan = null)
    {
        // A background agent can outlive the turn that started it. Then there is nobody left to ask.
        if (s_turn.Value is not { IsOpen: true } turn)
            return ApprovalAnswer.Denied;

        var question = new ApprovalQuestion(
            Guid.NewGuid().ToString("N"), toolName, input is { ValueKind: not JsonValueKind.Undefined } ? input : null, command, folder, plan);
        var key = (turn.ConnectionId, question.QuestionId);
        var waiting = new TaskCompletionSource<ApprovalAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        _open[key] = waiting;
        try
        {
            if (!turn.Ask(question))
                return ApprovalAnswer.Denied;
            using var stopped = ct.Register(() => waiting.TrySetResult(ApprovalAnswer.Denied));
            using var ended = turn.Ended.Register(() => waiting.TrySetResult(ApprovalAnswer.Denied));
            var answer = await waiting.Task.ConfigureAwait(false);
            return Enum.IsDefined(answer.Decision) ? answer : ApprovalAnswer.Denied;
        }
        finally
        {
            _open.TryRemove(key, out _);
        }
    }

    private sealed class Turn : IDisposable
    {
        private readonly CancellationTokenSource _ended;
        private readonly CancellationToken _token; // Stays readable after the source is disposed.
        private volatile bool _isOpen = true;

        internal Turn(string connectionId, Func<ApprovalQuestion, bool> ask, CancellationToken ct)
        {
            ConnectionId = connectionId;
            Ask = ask;
            _ended = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _token = _ended.Token;
        }

        internal string ConnectionId { get; }
        internal Func<ApprovalQuestion, bool> Ask { get; }
        internal CancellationToken Ended => _token;
        internal bool IsOpen => _isOpen;

        public void Dispose()
        {
            _isOpen = false;
            _ended.Cancel();
            _ended.Dispose();
            if (ReferenceEquals(s_turn.Value, this))
                s_turn.Value = null;
        }
    }
}
