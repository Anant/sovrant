using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Sovrant.Runtime.Conversation.Engines;

namespace Sovrant.Engine.Microsoft;

/// <summary>
/// Runs a chat's turn on Microsoft Agent Framework. The framework decides what happens next; asking the model and running
/// a tool go through <see cref="IAgentEngineTurn"/>, so providers, approvals and every other rule are Sovrant's own.
/// </summary>
public sealed class MicrosoftAgentEngine : IAgentEngine
{
    /// <inheritdoc/>
    public string Id => AgentEngines.Microsoft;

    /// <inheritdoc/>
    public string Name => "Microsoft Agent Framework";

    /// <inheritdoc/>
    public void EnsureAvailable()
    {
        using var model = new TurnChatClient(null);
        using var client = WithTools(model);
        _ = CreateAgent(client, []);
    }

    /// <inheritdoc/>
    public async Task RunAsync(IAgentEngineTurn turn, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(turn);
        using var model = new TurnChatClient(turn);
        using var client = WithTools(model);
        var agent = CreateAgent(client, [.. turn.Tools.Select(t => new TurnTool(t, turn))]);
        var session = await agent.CreateSessionAsync(ct).ConfigureAwait(false);
        // The turn itself passes text and tool results on to the person, so the updates have no other use.
        await foreach (var _ in agent.RunStreamingAsync(turn.UserMessage, session, cancellationToken: ct).ConfigureAwait(false))
        {
        }
    }

    /// <summary>Sovrant's turn has its own limits on rounds and errors, and ends with an answer; the framework's would just stop.</summary>
    private static FunctionInvokingChatClient WithTools(IChatClient model) => new(model)
    {
        MaximumIterationsPerRequest = int.MaxValue,
        MaximumConsecutiveErrorsPerRequest = int.MaxValue,
    };

    private static ChatClientAgent CreateAgent(FunctionInvokingChatClient client, IList<AITool> tools) =>
        new(client, new ChatClientAgentOptions
        {
            Name = "Sovrant",
            ChatOptions = new ChatOptions { Tools = tools },
            UseProvidedChatClientAsIs = true,
        });

    /// <summary>The model as the framework sees it. The turn keeps the conversation, so the messages passed in aren't needed.</summary>
    private sealed class TurnChatClient(IAgentEngineTurn? turn) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (turn is null) yield break;
            await foreach (var text in turn.NextReplyAsync(cancellationToken).ConfigureAwait(false))
                yield return new ChatResponseUpdate(ChatRole.Assistant, text);

            if (turn.ToolCalls.Count > 0)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant,
                    [.. turn.ToolCalls.Select(c => new FunctionCallContent(c.Id, c.Name, Arguments(c.Input)))])
                { FinishReason = ChatFinishReason.ToolCalls };
            }
        }

        private static Dictionary<string, object?> Arguments(JsonElement input) =>
            input.ValueKind == JsonValueKind.Object
                ? input.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal)
                : [];

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }
    }

    /// <summary>A Sovrant tool as the framework sees it.</summary>
    private sealed class TurnTool(AgentEngineTool tool, IAgentEngineTurn turn) : AIFunction
    {
        public override string Name => tool.Name;
        public override string Description => tool.Description;
        public override JsonElement JsonSchema => tool.InputSchema;

        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            var call = FunctionInvokingChatClient.CurrentContext?.CallContent
                ?? throw new InvalidOperationException($"'{Name}' can only be called by the model.");
            return await turn.RunToolAsync(call.CallId, cancellationToken).ConfigureAwait(false);
        }
    }
}
