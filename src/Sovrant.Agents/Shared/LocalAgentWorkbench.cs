using Sovrant.Agents.Templates;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Storage;

namespace Sovrant.Agents.Shared;

/// <summary><see cref="IAgentWorkbench"/> on this computer's own definitions and run ledger.</summary>
public sealed class LocalAgentWorkbench(
    AgentTemplateRegistry registry,
    AgentDefinitionWriter writer,
    AdHocAgentRunner runner,
    IAgentRunStore runs,
    IAuditStore audit) : IAgentWorkbench
{
    public Task<IReadOnlyList<AgentTemplate>> ListAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AgentTemplate>>([.. registry.All]);

    public Task SaveAsync(AgentTemplate template, CancellationToken ct = default) => writer.SaveAsync(template, ct);

    public Task DeleteAsync(string name, CancellationToken ct = default) => writer.DeleteAsync(name, ct);

    public Task<AdHocAgentRunResult> RunAsync(
        string name, string prompt, string workspaceId, string? projectId, string userId, string? folderId = null,
        IToolConfirmationHandler? asks = null, CancellationToken ct = default) =>
        runner.RunAsync(name, prompt, workspaceId, projectId, userId, folderId, ct: ct);

    public Task<IReadOnlyList<AgentRunRecord>> RunsAsync(AgentRunFilter? filter = null, int limit = 50, CancellationToken ct = default) =>
        runs.ListAsync(filter, limit, ct);

    public async Task SetRunPrivacyAsync(string runId, string userId, bool isPrivate, CancellationToken ct = default)
    {
        await runs.UpdatePrivacyAsync(runId, userId, isPrivate, ct).ConfigureAwait(false);
        await audit.LogPrivacyChangeAsync(userId, "agent_run", runId, isPrivate, ct).ConfigureAwait(false);
    }
}
