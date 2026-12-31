using System.Text.Json;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Engine;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Workflows;

/// <summary>
/// Orchestrates the "review before run" flow: generate a plan up front so a
/// human can inspect and edit it before anything executes, instead of only
/// ever planning and executing in the same breath the way a bare
/// <see cref="IWorkflowExecutor.RunAsync"/> call does. The workflow is in
/// <see cref="WorkflowStatus.AwaitingHuman"/> from the moment it is created, never
/// <see cref="WorkflowStatus.Planning"/>, so the background scheduler --
/// which polls exactly <c>Planning</c>/<c>Running</c> -- can't start
/// executing it before a person has reviewed the plan (Phase 162).
/// </summary>
public sealed class WorkflowPlanningService
{
    private readonly IWorkflowStore _store;
    private readonly IWorkflowPlanner _planner;
    private readonly WorkflowSessionNotifier _sessionNotifier;
    private readonly IUserPreferenceStore? _prefs;
    private readonly IProviderProfileStore? _profiles;
    private readonly IWorkspaceSettingsStore? _settings;

    public WorkflowPlanningService(
        IWorkflowStore store,
        IWorkflowPlanner planner,
        WorkflowSessionNotifier sessionNotifier,
        IUserPreferenceStore? prefs = null,
        IProviderProfileStore? profiles = null,
        IWorkspaceSettingsStore? settings = null)
    {
        _prefs = prefs;
        _profiles = profiles;
        _settings = settings;
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _sessionNotifier = sessionNotifier ?? throw new ArgumentNullException(nameof(sessionNotifier));
    }

    /// <summary>
    /// Creates a new workflow and immediately asks the planner to decompose
    /// the goal, landing the result in <see cref="WorkflowStatus.AwaitingHuman"/>
    /// for review. Calling <c>IWorkflowExecutor.RunAsync</c> afterward reuses
    /// this exact plan instead of generating a new one, so edits made via
    /// <see cref="SavePlanAsync"/> before running are preserved.
    ///
    /// If planning fails, the workflow is marked <see cref="WorkflowStatus.Failed"/> with the reason in
    /// its journal, and the error is rethrown. If the caller cancels, it is marked
    /// <see cref="WorkflowStatus.Cancelled"/>.
    /// </summary>
    public async Task<Workflow> GenerateAsync(
        string goal,
        string? sessionId = null,
        string? workspaceId = null,
        string? projectId = null,
        string? ownerUserId = null,
        string? folderId = null,
        CancellationToken ct = default)
    {
        var workflow = await _store.CreateForReviewAsync(goal, sessionId, workspaceId, projectId, ownerUserId, ct)
            .ConfigureAwait(false);
        try
        {
            return await PlanForReviewAsync(workflow, folderId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await _store.CancelAsync(workflow, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException ex)
        {
            // Nobody asked to stop: the model call was cut off, typically by its own timeout.
            var timeout = new TimeoutException("the model did not finish the plan in time", ex);
            await FailAsync(workflow, timeout).ConfigureAwait(false);
            throw timeout;
        }
        catch (Exception ex)
        {
            await FailAsync(workflow, ex).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<Workflow> PlanForReviewAsync(Workflow workflow, string? folderId, CancellationToken ct)
    {
        // Phase 154: the run's conversation is filed in the folder the caller is working in (null = the project's top level).
        await _sessionNotifier.NotifyCreatedAsync(workflow, folderId, ct).ConfigureAwait(false);

        // Plan on the owner's model pick, as the run itself does. Inside a chat, the conversation already carries it.
        var background = SessionContext.Current is null
            ? await BackgroundModel.ContextForAsync(workflow.OwnerUserId, workflow.WorkspaceId, workflow.SessionId, _prefs, _profiles, _settings, ct).ConfigureAwait(false)
            : null;
        using var asOwner = background is null ? null : SessionContext.Push(background);
        var plan = await _planner.PlanAsync(workflow, ct).ConfigureAwait(false);

        // While the model was planning, someone may have cancelled the workflow, or written its steps
        // by hand and even run them. Theirs wins.
        var current = (await _store.GetAsync(workflow.Id, ct).ConfigureAwait(false))!;
        if (current.Status != WorkflowStatus.AwaitingHuman
            || WorkflowPlanJson.TryDeserialize(current.PlanJson, current.Goal) is not null)
            return current;

        await _store.UpdateStateAsync(
            workflow.Id, WorkflowStatus.AwaitingHuman,
            planJson: WorkflowPlanJson.Serialize(plan), ct: ct).ConfigureAwait(false);
        await _store.AppendEventAsync(
            workflow.Id,
            WorkflowEventTypes.PlanRevised,
            WorkflowPlanReview.PlanRevisedPayload(plan),
            workflow.WorkspaceId, workflow.ProjectId, ct).ConfigureAwait(false);

        return (await _store.GetAsync(workflow.Id, ct).ConfigureAwait(false))!;
    }

    /// <summary>Records why planning failed. Not cancellable: the outcome must be saved even if the caller has gone.</summary>
    private async Task FailAsync(Workflow workflow, Exception error)
    {
        var none = CancellationToken.None;
        await _store.AppendEventAsync(
            workflow.Id,
            WorkflowEventTypes.Failed,
            JsonSerializer.Serialize(new { error = $"Planning failed: {error.Message}" }),
            workflow.WorkspaceId, workflow.ProjectId, none).ConfigureAwait(false);
        await _store.UpdateStateAsync(
            workflow.Id, WorkflowStatus.Failed,
            completedAt: DateTimeOffset.UtcNow, ct: none).ConfigureAwait(false);
        if (await _store.GetAsync(workflow.Id, none).ConfigureAwait(false) is { } failed)
            await _sessionNotifier.NotifyAsync(failed, none).ConfigureAwait(false);
    }

    /// <summary>
    /// Persists a human-edited plan for a workflow that has never actually
    /// run yet. Throws if the workflow has already started executing --
    /// at that point the plan is execution history, not a draft, and
    /// editing it would rewrite the record of what actually happened.
    /// </summary>
    public async Task<Workflow> SavePlanAsync(
        string workflowId,
        IReadOnlyList<RuntimeStep> steps,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(steps);
        if (steps.Count == 0)
            throw new ArgumentException("a plan needs at least one step", nameof(steps));

        var workflow = await _store.GetAsync(workflowId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"workflow {workflowId} not found");

        var events = await _store.GetEventsAsync(workflowId, ct).ConfigureAwait(false);
        if (events.Any(e => e.EventType == WorkflowEventTypes.RunStarted))
            throw new InvalidOperationException("cannot edit the plan for a workflow that has already run");

        var plan = new RuntimePlan(
            Id: $"plan-{Guid.NewGuid():N}",
            PlanVersion: 1,
            Goal: workflow.Goal,
            Steps: steps.Select((s, i) => s with { Index = i }).ToList(),
            CreatedAt: DateTimeOffset.UtcNow);

        await _store.UpdateStateAsync(
            workflowId, WorkflowStatus.AwaitingHuman,
            planJson: WorkflowPlanJson.Serialize(plan), ct: ct).ConfigureAwait(false);
        await _store.AppendEventAsync(
            workflowId,
            WorkflowEventTypes.PlanRevised,
            JsonSerializer.Serialize(new { plan_id = plan.Id, plan_version = plan.PlanVersion, edited = true }),
            workflow.WorkspaceId, workflow.ProjectId, ct).ConfigureAwait(false);

        return (await _store.GetAsync(workflowId, ct).ConfigureAwait(false))!;
    }
}
