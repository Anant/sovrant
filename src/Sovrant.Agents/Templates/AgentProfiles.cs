using Sovrant.Runtime.Conversation;

namespace Sovrant.Agents.Templates;

/// <summary>The agents people see on the Agents page, for chats that are opened with one.</summary>
internal sealed class AgentProfiles(AgentTemplateRegistry registry) : IAgentProfiles
{
    public AgentProfile? Find(string name) =>
        registry.TryGet(name) is { } template ? new(template.SystemPrompt, template.AllowedTools) : null;
}
