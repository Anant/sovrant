using System.Text.Json;

namespace Sovrant.Runtime.Conversation.Engines;

/// <summary>The engines a chat can run on (Phase 164), as saved in the setting and with each conversation.</summary>
public static class AgentEngines
{
    /// <summary>Sovrant's own loop in <see cref="ConversationRuntime"/>; the default. It is not an <see cref="IAgentEngine"/>.</summary>
    public const string Sovrant = "sovrant";

    /// <summary>Microsoft Agent Framework.</summary>
    public const string Microsoft = "microsoft";

    /// <summary>The name people see for an engine, or null for Sovrant's own, which is not named in a chat.</summary>
    public static string? NameOf(string? id) => id switch
    {
        null or "" or Sovrant => null,
        Microsoft => "Microsoft Agent Framework",
        _ => id,
    };
}

/// <summary>
/// Drives a chat's turns instead of Sovrant's own loop. It decides when to ask the model and when to run its tools, but
/// does both through <see cref="IAgentEngineTurn"/>, where providers, approvals, limits, saving and cost are.
/// </summary>
public interface IAgentEngine
{
    /// <summary>One of <see cref="AgentEngines"/>.</summary>
    string Id { get; }

    /// <summary>The name people see.</summary>
    string Name { get; }

    /// <summary>Throws when the engine can't run here. Called before a message is saved or sent.</summary>
    void EnsureAvailable();

    /// <summary>Runs one turn, until <see cref="IAgentEngineTurn.NextReplyAsync"/> gives a reply without tool calls.</summary>
    Task RunAsync(IAgentEngineTurn turn, CancellationToken ct = default);
}

/// <summary>One turn of a conversation, as an engine sees it.</summary>
public interface IAgentEngineTurn
{
    /// <summary>What the person wrote. <see cref="NextReplyAsync"/> already sends it, with the conversation before it.</summary>
    string UserMessage { get; }

    /// <summary>All tools this conversation could use. Which ones the model is offered is decided for each reply.</summary>
    IReadOnlyList<AgentEngineTool> Tools { get; }

    /// <summary>The tools the last reply asked for. Empty when the turn is over.</summary>
    IReadOnlyList<AgentEngineToolCall> ToolCalls { get; }

    /// <summary>Sends the results of the last reply's tools, if any, and streams the text of the model's next reply.</summary>
    IAsyncEnumerable<string> NextReplyAsync(CancellationToken ct = default);

    /// <summary>Runs a tool the last reply asked for, with every check, and returns what the model is told.</summary>
    Task<string> RunToolAsync(string callId, CancellationToken ct = default);
}

/// <summary>A tool that a conversation can use.</summary>
public sealed record AgentEngineTool(string Name, string Description, JsonElement InputSchema);

/// <summary>A tool call the model made.</summary>
public sealed record AgentEngineToolCall(string Id, string Name, JsonElement Input);
