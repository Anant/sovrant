using System.Runtime.CompilerServices;
using System.Text;
using Sovrant.Runtime.Conversation;

namespace Sovrant.Cli;

/// <summary>Holds reply text back for <c>--no-stream</c>.</summary>
internal static class ReplyBuffer
{
    /// <summary>
    /// The turn's events with each run of text joined into one, released before a tool is run, when the
    /// reply ends or fails, or when the model asks something.
    /// </summary>
    internal static async IAsyncEnumerable<RuntimeEvent> JoinText(
        IAsyncEnumerable<RuntimeEvent> events, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var text = new StringBuilder();
        await foreach (var ev in events.WithCancellation(ct).ConfigureAwait(false))
        {
            if (ev is RuntimeEvent.TextChunk chunk)
            {
                text.Append(chunk.Text);
                continue;
            }

            if (text.Length > 0 && EndsTheText(ev))
            {
                yield return new RuntimeEvent.TextChunk(text.ToString());
                text.Clear();
            }

            yield return ev;
        }

        if (text.Length > 0)
            yield return new RuntimeEvent.TextChunk(text.ToString());
    }

    private static bool EndsTheText(RuntimeEvent ev) =>
        ev is RuntimeEvent.ToolUseRequested or RuntimeEvent.TurnComplete or RuntimeEvent.ClarificationNeeded
            or RuntimeEvent.PlanPresented or { Failure: not null };
}
