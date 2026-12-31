using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Sovrant.Runtime.Conversation.Engines;

namespace Sovrant.Runtime.Conversation;

// Phase 164: running a turn on another engine than Sovrant's own loop.
public sealed partial class ConversationRuntime
{
    private readonly IAgentEngineSelector? _engines;

    /// <summary>The engine this conversation runs on; null until its first turn, or for Sovrant's own.</summary>
    private IAgentEngine? _engine;
    private bool _engineChosen;

    [LoggerMessage(Level = LogLevel.Error, Message = "Agent engine '{Engine}' could not start for session '{SessionId}'")]
    private static partial void LogEngineUnavailable(ILogger logger, Exception? ex, string engine, string sessionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Agent engine '{Engine}' failed during a turn of session '{SessionId}'")]
    private static partial void LogEngineFailed(ILogger logger, Exception ex, string engine, string sessionId);

    /// <summary>Keeps this conversation on Sovrant's own engine, for work that isn't a chat.</summary>
    internal void UseOwnEngine() => (_engine, _engineChosen) = (null, true);

    /// <summary>
    /// Picks the engine on the first turn. Returns the name of an engine that can't run here; nothing is decided then, so
    /// the person can try again or choose Sovrant's own.
    /// </summary>
    private async Task<string?> ChooseEngineAsync(CancellationToken ct)
    {
        if (_engineChosen || _engines is null)
            return null;

        var id = await _engines.SelectAsync(_sessionId, isNew: _history.Count == 0, ct).ConfigureAwait(false);
        if (id != AgentEngines.Sovrant)
        {
            var engine = _engines.Find(id);
            Exception? problem = null;
            if (engine is not null)
            {
#pragma warning disable CA1031 // whatever keeps it from starting, the person gets the same choice
                try { engine.EnsureAvailable(); }
                catch (Exception ex) { problem = ex; }
#pragma warning restore CA1031
            }
            if (engine is null || problem is not null)
            {
                LogEngineUnavailable(_logger, problem, id, _sessionId);
                return engine?.Name ?? AgentEngines.NameOf(id);
            }
            _engine = engine;
        }
        _engineChosen = true;
        return null;
    }

    /// <summary>Lets <paramref name="engine"/> drive the turn and passes on what happens in it.</summary>
    private async IAsyncEnumerable<RuntimeEvent> RunOnEngineAsync(
        IAgentEngine engine, TurnState turn, [EnumeratorCancellation] CancellationToken ct)
    {
        var events = Channel.CreateUnbounded<RuntimeEvent>(new UnboundedChannelOptions { SingleReader = true });
        using var abandoned = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var work = RunInFlow(turn.Flow, () => DriveAsync(engine, new EngineTurn(this, turn, events.Writer), turn, events.Writer, abandoned.Token));
        try
        {
            await foreach (var ev in events.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
                yield return ev;
        }
        finally
        {
            // Also when the caller stopped reading half-way: nothing of the turn may go on after it has ended.
            await abandoned.CancelAsync().ConfigureAwait(false);
            await ((Task)work).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        await work.ConfigureAwait(false);
    }

    private async Task<bool> DriveAsync(
        IAgentEngine engine, EngineTurn engineTurn, TurnState turn, ChannelWriter<RuntimeEvent> events, CancellationToken ct)
    {
        await Task.Yield(); // the reader starts while the engine works
        try
        {
            await engine.RunAsync(engineTurn, ct).ConfigureAwait(false);
            turn.OriginalCt.ThrowIfCancellationRequested();
            if (!turn.Ended)
                events.TryWrite(new RuntimeEvent.RuntimeError($"{engine.Name} stopped before the reply was finished."));
        }
        catch (OperationCanceledException) when (!turn.OriginalCt.IsCancellationRequested)
        {
            turn.TimedOut |= !turn.Ended;
        }
#pragma warning disable CA1031 // an engine is someone else's code: its failures end the turn, not the app
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogEngineFailed(_logger, ex, engine.Id, _sessionId);
            events.TryWrite(new RuntimeEvent.RuntimeError($"{engine.Name} failed: {ex.Message}"));
        }
#pragma warning restore CA1031
        finally
        {
            turn.Ended = true;
            events.TryComplete();
        }
        return true;
    }

    /// <summary>The turn as the engine sees it: the same steps Sovrant's own loop takes.</summary>
    private sealed class EngineTurn(ConversationRuntime runtime, TurnState turn, ChannelWriter<RuntimeEvent> events) : IAgentEngineTurn
    {
        public string UserMessage => turn.UserMessage;

        public IReadOnlyList<AgentEngineTool> Tools { get; } =
            [.. WithAttachmentTool(runtime._toolRegistry.GetDefinitions(), turn.HasFiles)
                .Append(Sovrant.Runtime.Tools.ToolGroups.Loader(Sovrant.Runtime.Tools.ToolGroups.All, runtime._toolGroups))
                .Select(d => new AgentEngineTool(d.Name, d.Description ?? string.Empty, d.InputSchema))];

        public IReadOnlyList<AgentEngineToolCall> ToolCalls { get; private set; } = [];

        public async IAsyncEnumerable<string> NextReplyAsync([EnumeratorCancellation] CancellationToken ct = default)
        {
            ToolCalls = [];
            if (turn.ToolCalls.Count > 0 && !turn.Ended)
            {
                // An engine doesn't run a call to a tool it doesn't know. The model still has to be told.
                await RunThroughAsync(turn.ToolCalls.Count - 1, ct).ConfigureAwait(false);
                if (!turn.Ended && runtime.FinishRound(turn) is { } failure)
                    events.TryWrite(new RuntimeEvent.RuntimeError(failure));
            }
            if (turn.Ended) yield break;

            await foreach (var ev in runtime.NextReplyAsync(turn, ct).ConfigureAwait(false))
            {
                events.TryWrite(ev);
                if (ev is RuntimeEvent.TextChunk { Text: var text })
                    yield return text;
            }
            if (!turn.Ended)
                ToolCalls = [.. turn.ToolCalls.Select(c => new AgentEngineToolCall(c.Id, c.Name, c.Input))];
        }

        public async Task<string> RunToolAsync(string callId, CancellationToken ct = default)
        {
            var index = turn.ToolCalls.FindIndex(c => c.Id == callId);
            if (index < 0)
                throw new InvalidOperationException($"The last reply has no tool call '{callId}'.");
            await RunThroughAsync(index, ct).ConfigureAwait(false);
            return index < turn.Results.Count ? turn.Results[index].Output : string.Empty;
        }

        /// <summary>Runs the calls up to <paramref name="index"/> that haven't run yet: one at a time and in order, like Sovrant's own loop.</summary>
        private async Task RunThroughAsync(int index, CancellationToken ct)
        {
            while (turn.Results.Count <= index && !turn.Ended)
            {
                await foreach (var ev in runtime.RunToolAsync(turn, turn.ToolCalls[turn.Results.Count], ct).ConfigureAwait(false))
                    events.TryWrite(ev);
            }
        }
    }
}
