namespace Sovrant.Runtime.Conversation;

/// <summary>The words on a plan card, the same on Web and Desktop (Phase 152).</summary>
public static class PlanCardText
{
    public const string Title = "Plan";
    public const string Approve = "Approve and run";
    public const string Edit = "Edit steps";
    public const string Decline = "Don't run";
    public const string AddStep = "Add a step";
    public const string CancelEdit = "Undo changes";
    public const string Note = "Commands and new folders still ask as they come up.";

    /// <summary>The line beside the title while the plan waits for an answer.</summary>
    public static string NeedsApproval(int steps) => $"{Count(steps)} · needs your approval";

    /// <summary>The line beside the title once the plan runs.</summary>
    /// <param name="steps">The plan as it stands.</param>
    /// <param name="live">Whether the reply is still running. A step left open by a reply that ended isn't running any more.</param>
    public static string Progress(IReadOnlyList<PlanStep> steps, bool live)
    {
        ArgumentNullException.ThrowIfNull(steps);
        for (var i = 0; live && i < steps.Count; i++)
        {
            if (steps[i].State == PlanStepState.Running)
                return $"Step {i + 1} of {steps.Count}";
        }

        var done = steps.Count(s => s.State == PlanStepState.Done);
        return done == 0 && steps.All(s => s.State != PlanStepState.Failed) ? Count(steps.Count)
            : done == steps.Count ? $"{Count(done)} · done"
            : $"{done} of {steps.Count} done";
    }

    /// <summary>The state to draw: see <see cref="Progress"/> about steps left open.</summary>
    public static PlanStepState Shown(PlanStep step, bool live)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step.State == PlanStepState.Running && !live ? PlanStepState.Waiting : step.State;
    }

    /// <summary>The state in words, for a screen reader and the pointer.</summary>
    public static string Describe(PlanStepState state) => state switch
    {
        PlanStepState.Running => "Running",
        PlanStepState.Done => "Done",
        PlanStepState.Failed => "Failed",
        _ => "Not done yet",
    };

    private static string Count(int steps) => steps == 1 ? "1 step" : $"{steps} steps";
}
