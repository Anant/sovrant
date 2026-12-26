namespace Sovrant.Runtime.Conversation;

/// <summary>What a chat with an agent takes from that agent.</summary>
/// <param name="SystemPrompt">The agent's instructions.</param>
/// <param name="AllowedTools">The tools it may use. Empty means all.</param>
public sealed record AgentProfile(string SystemPrompt, IReadOnlyList<string> AllowedTools);

/// <summary>Finds an agent by name, for chats that are opened with one.</summary>
public interface IAgentProfiles
{
    /// <summary>The agent, or null when there is none with this name.</summary>
    AgentProfile? Find(string name);
}
