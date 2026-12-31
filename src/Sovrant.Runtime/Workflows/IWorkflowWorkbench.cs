using Sovrant.Runtime.Engine;

namespace Sovrant.Runtime.Workflows;

/// <summary>
/// What the Workflows page does with workflows: here on this computer, or on a Sovrant Server (Phase 146 step 4).
/// </summary>
public interface IWorkflowWorkbench
{
    /// <summary>Workflows, newest first. A null owner lists everyone's, which only an admin may do on a server.</summary>
    Task<IReadOnlyList<Workflow>> ListAsync(string? ownerUserId, int limit, CancellationToken ct = default);

    Task<IReadOnlyList<WorkflowEvent>> EventsAsync(string id, CancellationToken ct = default);

    /// <summary>How far each step of the latest run has come, by its index in the plan.</summary>
    Task<IReadOnlyDictionary<int, WorkflowStepProgress>> ProgressAsync(
        string id, WorkflowStatus status, IReadOnlyList<WorkflowEvent> events, CancellationToken ct = default);

    /// <summary>Adds a workflow for the scheduler to pick up.</summary>
    Task<Workflow> CreateAsync(string goal, string? workspaceId, string? projectId, string? userId, string? folderId, CancellationToken ct = default);

    /// <summary>Adds a workflow with a plan to review before it runs.</summary>
    Task<Workflow> PlanAsync(string goal, string? workspaceId, string? projectId, string? userId, string? folderId, CancellationToken ct = default);

    Task SavePlanAsync(string id, IReadOnlyList<RuntimeStep> steps, CancellationToken ct = default);

    /// <summary>Runs the next cycle. On a server it returns once the run is under way.</summary>
    Task RunAsync(string id, CancellationToken ct = default);

    Task CancelAsync(string id, CancellationToken ct = default);

    /// <summary>The workflow and its journal as Markdown.</summary>
    Task<string> ExportAsync(string id, CancellationToken ct = default);
}
