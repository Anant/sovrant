using System.Text.Json;
using Sovrant.Runtime.Engine;

namespace Sovrant.Runtime.Workflows;

/// <summary>
/// Phase 162 — what a run may do with the plan of a workflow, shared by every
/// <see cref="IWorkflowExecutor"/> so none of them runs a plan nobody has seen.
/// </summary>
public static class WorkflowPlanReview
{
    /// <summary>
    /// The plan written (and possibly edited) for review that <paramref name="workflow"/> must run as it
    /// is, or null when the executor should plan for itself: the workflow was created to run straight
    /// away, or it has run before, so its saved plan is history.
    /// </summary>
    /// <exception cref="WorkflowPlanNotReadyException">It was created for review and has no plan yet.</exception>
    public static RuntimePlan? PlanToRun(Workflow workflow, IReadOnlyList<WorkflowEvent> events)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        ArgumentNullException.ThrowIfNull(events);

        if (events.Any(e => e.EventType == WorkflowEventTypes.RunStarted))
            return null;
        var plan = WorkflowPlanJson.TryDeserialize(workflow.PlanJson, workflow.Goal);
        if (plan is null && workflow.Status == WorkflowStatus.AwaitingHuman)
            throw new WorkflowPlanNotReadyException();
        return plan;
    }

    /// <summary>The payload of a <see cref="WorkflowEventTypes.PlanRevised"/> event for a plan the planner wrote.</summary>
    public static string PlanRevisedPayload(RuntimePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return JsonSerializer.Serialize(new { plan_id = plan.Id, plan_version = plan.PlanVersion, reason = plan.StandInReason });
    }

    /// <summary>
    /// Why the current plan only repeats the goal, or null when the model wrote it or a person has edited it since.
    /// </summary>
    public static string? StandInReason(IReadOnlyList<WorkflowEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        return events.LastOrDefault(e => e.EventType == WorkflowEventTypes.PlanRevised) is { } revised ? ReasonFor(revised) : null;
    }

    /// <summary>The reason recorded with <paramref name="workflowEvent"/> (why it failed or paused), or null.</summary>
    public static string? ReasonFor(WorkflowEvent workflowEvent)
    {
        ArgumentNullException.ThrowIfNull(workflowEvent);
        try
        {
            using var doc = JsonDocument.Parse(workflowEvent.PayloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            foreach (var name in (ReadOnlySpan<string>)["error", "reason"])
            {
                if (doc.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(value.GetString()))
                    return value.GetString();
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A workflow created for review was asked to run before it had a plan to review.</summary>
public sealed class WorkflowPlanNotReadyException : InvalidOperationException
{
    private const string DefaultMessage =
        "This workflow has no plan to review yet. Wait for the plan, add the steps yourself, or cancel the workflow.";

    public WorkflowPlanNotReadyException() : base(DefaultMessage) { }
    public WorkflowPlanNotReadyException(string message) : base(message) { }
    public WorkflowPlanNotReadyException(string message, Exception innerException) : base(message, innerException) { }
}
