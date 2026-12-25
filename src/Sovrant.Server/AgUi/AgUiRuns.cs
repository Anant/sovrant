using System.Collections.Concurrent;
using System.Threading.Channels;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Server.AgUi;

/// <summary>Something a turn produced: an event, or a question that waits for the person.</summary>
internal sealed record AgUiSignal(RuntimeEvent? Event, ApprovalQuestion? Question);

/// <summary>A turn that runs apart from the request that started it, so that it can wait between two requests.</summary>
// The token source is left to the garbage collector: a turn can be taken, stopped or run out from different requests,
// and disposing it would turn a harmless late call into a failure.
#pragma warning disable CA1001
internal sealed class AgUiTurn(CancellationTokenSource stop)
#pragma warning restore CA1001
{
    public string ConnectionId { get; } = "agui:" + Guid.NewGuid().ToString("N");

    public Channel<AgUiSignal> Signals { get; } = Channel.CreateUnbounded<AgUiSignal>(new() { SingleReader = true });

    public CancellationTokenSource Stop { get; } = stop;

    public Task Completion { get; set; } = Task.CompletedTask;

    /// <summary>What the person has been asked, while the turn is held.</summary>
    public ApprovalQuestion? Question { get; set; }

    public DateTimeOffset HeldAt { get; set; }

    /// <summary>Ends the turn and waits until it has let go of the conversation.</summary>
    public async Task StopAsync()
    {
        await Stop.CancelAsync().ConfigureAwait(false);
        await Completion.ConfigureAwait(false);
    }
}

/// <summary>
/// Phase 163: the turns that are waiting for an answer. AG-UI ends a run to ask and answers in the next one, so the
/// turn is held here in between, for a limited time, and only its own person can take it up again.
/// </summary>
internal sealed class AgUiRuns
{
    /// <summary>How long a question can wait.</summary>
    internal static readonly TimeSpan Wait = TimeSpan.FromMinutes(10);

    private const int MaxHeldPerPerson = 5;

    private readonly ConcurrentDictionary<(string UserId, string ThreadId), AgUiTurn> _held = new();

    /// <summary>Takes a held turn, which then belongs to the caller. Null when nothing is waiting.</summary>
    internal AgUiTurn? Take(string userId, string threadId)
    {
        if (!_held.TryRemove((userId, threadId), out var turn)) return null;
        turn.Stop.CancelAfter(Timeout.InfiniteTimeSpan);
        return turn;
    }

    /// <summary>Holds a turn until it is taken or the time runs out, which ends it.</summary>
    internal async Task HoldAsync(string userId, string threadId, AgUiTurn turn)
    {
        turn.HeldAt = DateTimeOffset.UtcNow;
        var previous = Take(userId, threadId);
        _held[(userId, threadId)] = turn;
        turn.Stop.CancelAfter(Wait);

        // A turn that ends while held, because nobody answered, leaves the list.
        _ = turn.Completion.ContinueWith(
            _ => _held.TryRemove(KeyValuePair.Create((userId, threadId), turn)),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        if (previous is not null) await previous.StopAsync().ConfigureAwait(false);

        // Each held turn keeps a conversation open, so one person cannot collect them without end.
        foreach (var oldest in _held.Where(h => h.Key.UserId == userId).OrderByDescending(h => h.Value.HeldAt).Skip(MaxHeldPerPerson).ToList())
        {
            if (Take(userId, oldest.Key.ThreadId) is { } extra) await extra.StopAsync().ConfigureAwait(false);
        }
    }
}
