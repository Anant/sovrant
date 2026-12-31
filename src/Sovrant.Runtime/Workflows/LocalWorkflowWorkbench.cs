using Sovrant.Runtime.Engine;
using Sovrant.Runtime.Storage;

namespace Sovrant.Runtime.Workflows;

/// <summary><see cref="IWorkflowWorkbench"/> on this computer's own store and engine.</summary>
public sealed class LocalWorkflowWorkbench(
    IWorkflowStore store,
    IWorkflowExecutor executor,
    IRuntimeTraceStore traces,
    WorkflowPlanningService planner,
    WorkflowSessionNotifier notifier,
    WorkflowExportService exporter) : IWorkflowWorkbench
{
    public Task<IReadOnlyList<Workflow>> ListAsync(string? ownerUserId, int limit, CancellationToken ct = default) =>
        store.ListAsync(ownerUserId, status: null, limit: limit, ct: ct);

    public async Task<IReadOnlyList<WorkflowEvent>> EventsAsync(string id, CancellationToken ct = default) =>
        [.. await store.GetEventsAsync(id, ct).ConfigureAwait(false)];

    public Task<IReadOnlyDictionary<int, WorkflowStepProgress>> ProgressAsync(
        string id, WorkflowStatus status, IReadOnlyList<WorkflowEvent> events, CancellationToken ct = default) =>
        WorkflowStepProgress.LoadAsync(traces, status, events, ct);

    public async Task<Workflow> CreateAsync(
        string goal, string? workspaceId, string? projectId, string? userId, string? folderId, CancellationToken ct = default)
    {
        var workflow = await store.CreateAsync(goal, workspaceId: workspaceId, projectId: projectId, ownerUserId: userId, ct: ct).ConfigureAwait(false);
        await notifier.NotifyCreatedAsync(workflow, folderId, ct).ConfigureAwait(false);
        return workflow;
    }

    public Task<Workflow> PlanAsync(
        string goal, string? workspaceId, string? projectId, string? userId, string? folderId, CancellationToken ct = default) =>
        planner.GenerateAsync(goal, workspaceId: workspaceId, projectId: projectId, ownerUserId: userId, folderId: folderId, ct: ct);

    public Task SavePlanAsync(string id, IReadOnlyList<RuntimeStep> steps, CancellationToken ct = default) =>
        planner.SavePlanAsync(id, steps, ct);

    public Task RunAsync(string id, CancellationToken ct = default) => executor.RunAsync(id, ct);

    public async Task CancelAsync(string id, CancellationToken ct = default)
    {
        if (await store.GetAsync(id, ct).ConfigureAwait(false) is { } workflow)
            await store.CancelAsync(workflow, ct).ConfigureAwait(false);
    }

    public Task<string> ExportAsync(string id, CancellationToken ct = default) => exporter.ExportMarkdownAsync(id, ct);
}
