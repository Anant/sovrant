using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Conversation.Engines;

namespace Sovrant.Engine.Microsoft;

public static class ServiceCollectionExtensions
{
    /// <summary>Makes Microsoft Agent Framework available as an engine for chats (Phase 164). An admin turns it on in Governance.</summary>
    public static IServiceCollection AddMicrosoftAgentEngine(this IServiceCollection services) =>
        services.AddSingleton<IAgentEngine, MicrosoftAgentEngine>();
}
