using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sovrant.Agents.Models;
using Sovrant.Agents.Teams;
using Sovrant.Agents.Templates;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Hooks;
using Sovrant.Runtime.Tools;

namespace Sovrant.Agents.Shared;

/// <summary>
/// Creates configured <see cref="SovrantAgent"/> instances from <see cref="TeamMemberInfo"/>
/// or raw parameters. Resolves transient <see cref="IConversationRuntime"/> from DI with
/// role-specific system prompts and optional tool filtering.
/// </summary>
public sealed class SovrantAgentFactory
{
    private readonly IServiceProvider _services;
    private readonly ILoggerFactory _loggerFactory;

    public SovrantAgentFactory(IServiceProvider services, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _services = services;
        _loggerFactory = loggerFactory;
    }

    /// <summary>Creates a <see cref="SovrantAgent"/> from a team member definition.</summary>
    public SovrantAgent Create(TeamMemberInfo member, IToolExecutor? executorOverride = null, IToolRegistry? toolsOverride = null)
    {
        ArgumentNullException.ThrowIfNull(member);

        var systemPrompt = AgentPrompts.GetSystemPrompt(member.Role, member.SystemPrompt);
        var runtime = CreateRuntime(systemPrompt, member.AllowedTools, member.Model, executorOverride, toolsOverride);
        var logger = _loggerFactory.CreateLogger($"Sovrant.Agents.{member.Name}");
        return new SovrantAgent(member.Name, member.Role, runtime, logger);
    }

    /// <summary>Creates a <see cref="SovrantAgent"/> from an <see cref="AgentTemplate"/>.</summary>
    /// <param name="template">The template providing system prompt and tool restrictions.</param>
    /// <param name="customInstructions">Additional instructions appended to the template's prompt.</param>
    /// <param name="modelOverride">Explicit model override. Resolved via ModelLevels if null.</param>
    /// <param name="executorOverride">Optional tool executor override (e.g. for swarm file-lock enforcement).</param>
    /// <param name="toolsOverride">Optional set of tools to choose from, instead of every registered one.</param>
    public SovrantAgent Create(
        AgentTemplate template,
        string? customInstructions = null,
        string? modelOverride = null,
        IToolExecutor? executorOverride = null,
        IToolRegistry? toolsOverride = null)
    {
        ArgumentNullException.ThrowIfNull(template);

        var prompt = string.IsNullOrWhiteSpace(customInstructions)
            ? template.SystemPrompt
            : template.SystemPrompt + "\n\n" + customInstructions;

        var tools = template.AllowedTools.Count > 0 ? template.AllowedTools : null;
        var runtime = CreateRuntime(prompt, tools, ModelFor(modelOverride, template.RecommendedLevel), executorOverride, toolsOverride);
        var logger = _loggerFactory.CreateLogger($"Sovrant.Agents.{template.Name}");
        return new SovrantAgent(template.Name, template.Role, runtime, logger);
    }

    /// <summary>Creates a <see cref="SovrantAgent"/> from raw parameters.</summary>
    public SovrantAgent Create(
        string name,
        AgentRole role,
        string? customInstructions = null,
        IReadOnlyList<string>? allowedTools = null,
        IToolExecutor? executorOverride = null,
        IToolRegistry? toolsOverride = null)
    {
        var systemPrompt = AgentPrompts.GetSystemPrompt(role, customInstructions);
        var runtime = CreateRuntime(systemPrompt, allowedTools, modelOverride: null, executorOverride, toolsOverride);
        var logger = _loggerFactory.CreateLogger($"Sovrant.Agents.{name}");
        return new SovrantAgent(name, role, runtime, logger);
    }

    /// <summary>Returns the default <see cref="IToolExecutor"/> from DI (for wrapping in decorators).</summary>
    public IToolExecutor GetDefaultExecutor() =>
        _services.GetRequiredService<IToolExecutor>();

    /// <summary>
    /// The model an agent has to use, or null for the conversation's: the one it was given, else the one configured for its
    /// level. Those belong to the install's provider, so a conversation on a provider of its own keeps its own model.
    /// </summary>
    private string? ModelFor(string? given, RecommendedLevel level)
    {
        if (!string.IsNullOrWhiteSpace(given)) return given;
        if (SessionContext.Current?.ProviderProfileId is { Length: > 0 }) return null;
        var config = _services.GetRequiredService<Runtime.Config.SovrantConfig>();
        var model = ResolveModel(null, level, config);
        return model == config.Model ? null : model;
    }

    /// <summary>
    /// Resolves the model to use for an agent.
    /// Priority: explicit <paramref name="userOverride"/> → <c>ModelLevels[level]</c> → session default.
    /// </summary>
    internal static string ResolveModel(
        string? userOverride,
        RecommendedLevel level,
        Runtime.Config.SovrantConfig config)
    {
        if (!string.IsNullOrWhiteSpace(userOverride)) return userOverride;
        if (config.ModelLevels.TryGetValue(level.ToString(), out var levelModel)) return levelModel;
        return config.Model;
    }

    private ConversationRuntime CreateRuntime(
        string systemPrompt,
        IReadOnlyList<string>? allowedTools,
        string? modelOverride,
        IToolExecutor? executor,
        IToolRegistry? tools)
    {
        if (allowedTools is { Count: > 0 })
        {
            tools = new FilteredToolRegistry(
                tools ?? _services.GetRequiredService<IToolRegistry>(), new HashSet<string>(allowedTools, StringComparer.Ordinal));
        }
        if (tools is not null)
            executor = new RestrictedToolExecutor(executor ?? GetDefaultExecutor(), tools);

        return ConversationRuntimeFactory.CreateAgent(_services, systemPrompt, modelOverride, executor, tools);
    }
}
