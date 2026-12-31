using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Conversation.Engines;

/// <summary>Which engine a conversation runs on: the one it started with, or for a new one what the admin chose.</summary>
public interface IAgentEngineSelector
{
    /// <summary>The id of the conversation's engine.</summary>
    Task<string> SelectAsync(string sessionId, bool isNew, CancellationToken ct = default);

    /// <summary>The engine with this id, or null when it isn't part of this app.</summary>
    IAgentEngine? Find(string id);

    /// <summary>Saves the engine a conversation runs on, so a later change of the setting doesn't alter it.</summary>
    Task KeepAsync(string sessionId, string id, string? ownerUserId = null, CancellationToken ct = default);
}

/// <inheritdoc/>
public sealed class AgentEngineSelector(
    IEnumerable<IAgentEngine> engines, ISessionStore sessions, IWorkspaceSettingsStore? settings = null) : IAgentEngineSelector
{
    private readonly List<IAgentEngine> _engines = [.. engines];

    /// <inheritdoc/>
    public async Task<string> SelectAsync(string sessionId, bool isNew, CancellationToken ct = default)
    {
        if (await sessions.GetEngineAsync(sessionId, ct).ConfigureAwait(false) is { Length: > 0 } own)
            return own;
        // Conversations from before there was a choice have none saved.
        if (!isNew || settings is null)
            return AgentEngines.Sovrant;
        return await settings.GetGlobalAsync(WorkspaceSettingsKeys.AgentEngine, ct).ConfigureAwait(false) is AgentEngines.Microsoft
            ? AgentEngines.Microsoft
            : AgentEngines.Sovrant;
    }

    /// <inheritdoc/>
    public IAgentEngine? Find(string id) => _engines.Find(e => string.Equals(e.Id, id, StringComparison.Ordinal));

    /// <inheritdoc/>
    public Task KeepAsync(string sessionId, string id, string? ownerUserId = null, CancellationToken ct = default) =>
        sessions.SetEngineAsync(sessionId, id, ownerUserId, ct);
}
