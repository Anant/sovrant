using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sovrant.Api.Capabilities;
using Sovrant.Api.Routing;
using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Hooks;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Memory;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Tools;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Conversation;

/// <summary>
/// Builds a <see cref="ConversationRuntime"/> that differs from the default one in a few ways: a chat with a chosen agent,
/// or an agent working on a task. Everything not overridden is what an ordinary chat gets, so these don't fall behind it.
/// </summary>
public static class ConversationRuntimeFactory
{
    /// <summary>A chat with a person, with its own system prompt, provider router or tools.</summary>
    /// <param name="services">The app's services.</param>
    /// <param name="systemPrompt">The chosen agent's instructions, or null for Sovrant's own.</param>
    /// <param name="router">Picks the provider, or null for the default.</param>
    /// <param name="allowedTools">
    /// The chosen agent's tools, or null or empty for all. Integrations are ticked by the person for the chat itself,
    /// so their tools stay on offer.
    /// </param>
    public static ConversationRuntime CreateChat(
        IServiceProvider services, string? systemPrompt, ISmartRouter? router = null, IReadOnlyList<string>? allowedTools = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var executor = services.GetRequiredService<IToolExecutor>();
        var tools = services.GetRequiredService<IToolRegistry>();
        var mcpClients = services.GetService<McpClientRegistry>();
        if (allowedTools is { Count: > 0 })
        {
            tools = new FilteredToolRegistry(
                tools,
                allowedTools.ToHashSet(StringComparer.OrdinalIgnoreCase),
                name => mcpClients?.ToolToServer.ContainsKey(name) == true);
            executor = new RestrictedToolExecutor(executor, tools);
        }
        return new ConversationRuntime(
            router ?? services.GetRequiredService<ISmartRouter>(),
            executor,
            tools,
            services.GetRequiredService<ISessionStore>(),
            services.GetRequiredService<SovrantConfig>(),
            services.GetRequiredService<ILogger<ConversationRuntime>>(),
            services.GetService<IHookRunner>(),
            services.GetService<MemoryInjector>(),
            systemPromptOverride: systemPrompt,
            capabilityRegistry: services.GetService<IModelCapabilityRegistry>(),
            intentGate: services.GetService<Governance.IIntentGate>(),
            costFacade: services.GetService<Metrics.CostModelLoggerFacade>(),
            settings: services.GetService<IWorkspaceSettingsStore>(),
            compaction: services.GetService<ILiveSettings<CompactionSettings>>(),
            approvalCache: services.GetService<Permissions.IPerTurnApprovalCache>(),
            mcpClients: mcpClients,
            capabilityCatalog: services.GetService<Prompt.ICapabilityCatalog>(),
            artifactStore: services.GetService<IArtifactStore>(),
            sanitizer: services.GetService<TrustBoundary.IPromptSanitizer>(),
            knowledgeRouter: services.GetService<Prompt.IKnowledgeRouter>(),
            attributionStore: services.GetService<Knowledge.IKnowledgeAttributionStore>(),
            workspaceService: services.GetService<IWorkspaceService>(),
            folders: services.GetService<Folders.IFolderService>(),
            chatFiles: services.GetService<ChatFiles.LocalChatFileStore>(),
            usageStore: services.GetService<Storage.ITokenUsageStore>(),
            engines: services.GetService<Engines.IAgentEngineSelector>(),
            checkPlanner: services.GetService<Checks.ICheckPlanner>(),
            library: services.GetService<Library.ILibraryService>(),
            skills: services.GetService<Skills.ISkillService>(),
            projects: services.GetService<Projects.IProjectService>())
        {
            UsesChatFolder = services.GetService<Folders.CommandLineWorkingDirectory>() is null,
            LoadsToolGroups = allowedTools is not { Count: > 0 },
        };
    }

    /// <summary>
    /// An agent working on a task it was given. Differs from a chat where nobody is there to talk to: tools are always on
    /// offer and it is never asked to clarify, and it gets no memories or knowledge pages of its own.
    /// It always runs on Sovrant's own engine.
    /// </summary>
    /// <param name="services">The app's services.</param>
    /// <param name="systemPrompt">The agent's instructions, or null for Sovrant's own.</param>
    /// <param name="model">The model this agent has to use, or null for the conversation's.</param>
    /// <param name="executor">Runs the tools, or null for the default.</param>
    /// <param name="registry">The tools the agent has, or null for all.</param>
    public static ConversationRuntime CreateAgent(
        IServiceProvider services, string? systemPrompt, string? model = null, IToolExecutor? executor = null, IToolRegistry? registry = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new ConversationRuntime(
            services.GetRequiredService<ISmartRouter>(),
            executor ?? services.GetRequiredService<IToolExecutor>(),
            registry ?? services.GetRequiredService<IToolRegistry>(),
            services.GetRequiredService<ISessionStore>(),
            services.GetRequiredService<SovrantConfig>(),
            services.GetRequiredService<ILogger<ConversationRuntime>>(),
            services.GetService<IHookRunner>(),
            systemPromptOverride: systemPrompt,
            capabilityRegistry: services.GetService<IModelCapabilityRegistry>(),
            costFacade: services.GetService<Metrics.CostModelLoggerFacade>(),
            settings: services.GetService<IWorkspaceSettingsStore>(),
            compaction: services.GetService<ILiveSettings<CompactionSettings>>(),
            // Started from a chat, "allow for this turn" given there covers the agent too, so it opens no scope of its own.
            approvalCache: TurnContext.Current is null ? services.GetService<Permissions.IPerTurnApprovalCache>() : null,
            mcpClients: services.GetService<McpClientRegistry>(),
            capabilityCatalog: services.GetService<Prompt.ICapabilityCatalog>(),
            sanitizer: services.GetService<TrustBoundary.IPromptSanitizer>(),
            workspaceService: services.GetService<IWorkspaceService>(),
            folders: services.GetService<Folders.IFolderService>(),
            chatFiles: services.GetService<ChatFiles.LocalChatFileStore>(),
            checkPlanner: services.GetService<Checks.ICheckPlanner>(),
            usageStore: services.GetService<Storage.ITokenUsageStore>(),
            library: services.GetService<Library.ILibraryService>(),
            skills: services.GetService<Skills.ISkillService>(),
            projects: services.GetService<Projects.IProjectService>())
        {
            AgentModel = model,
            AlwaysOfferTools = true,
            LoadsToolGroups = registry is null,
            UsesChatFolder = services.GetService<Folders.CommandLineWorkingDirectory>() is null,
        };
    }
}
