using System.Text;
using Microsoft.Extensions.Logging;
using Sovrant.Agents.Models;
using Sovrant.Runtime.Conversation;

namespace Sovrant.Agents.Shared;

/// <summary>
/// An in-process agent backed by a <see cref="IConversationRuntime"/>. Runs a full
/// agentic turn (including tool use) against the LLM and collects the text output.
/// </summary>
public sealed partial class SovrantAgent : BaseAgent
{
    private readonly IConversationRuntime _runtime;

    [LoggerMessage(Level = LogLevel.Error, Message = "Agent '{AgentName}' failed on task '{TaskId}'")]
    private static partial void LogAgentFailed(ILogger logger, Exception ex, string agentName, string taskId);

    public SovrantAgent(
        string name,
        AgentRole role,
        IConversationRuntime runtime,
        ILogger logger)
        : base(name, role, logger)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
    }

    /// <summary>
    /// Binds this agent's runtime to a specific session id so its turns are
    /// persisted under that id. Used by <see cref="AdHocAgentRunner"/> to align
    /// the runtime's session id with the agent_runs ledger RunId, which lets
    /// the Activity drill-down find the run by its RunId.
    /// </summary>
    public Task InitializeSessionAsync(string sessionId, string? ownerUserId = null, CancellationToken ct = default)
        => _runtime.InitializeSessionAsync(sessionId, ownerUserId, ct);

    /// <inheritdoc/>
    public override async Task<AgentResult> HandleAsync(AgentTask task, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(task);

        var text = new StringBuilder();
        string? error = null;
        int inputTokens = 0, outputTokens = 0;
        decimal? cost = null;
        try
        {
            // Read to the end after an error too: what the turn cost comes last.
            await foreach (var ev in _runtime.RunTurnAsync(task.Prompt, ct).ConfigureAwait(false))
            {
                switch (ev)
                {
                    case RuntimeEvent.TextChunk chunk:
                        text.Append(chunk.Text);
                        break;
                    case RuntimeEvent.RuntimeError failure:
                        error ??= failure.Message;
                        break;
                    case RuntimeEvent.TurnComplete done:
                        (inputTokens, outputTokens) = (done.InputTokens, done.OutputTokens);
                        break;
                    case RuntimeEvent.TurnCost spent:
                        cost = spent.EstimatedUsd;
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // The caller knows whether this was a time limit or someone pressing Stop.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogAgentFailed(Logger, ex, Name, task.Id);
            error = ex.Message;
        }

        var output = error is null && text.Length == 0 ? "(agent returned no output)" : text.ToString();
        return new AgentResult(task.Id, error is null, output, error)
        {
            InputTokens = inputTokens,
            OutputTokens = outputTokens,
            CostUsd = cost,
        };
    }
}
