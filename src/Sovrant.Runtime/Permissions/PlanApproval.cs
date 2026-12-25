using System.Text.Json.Serialization;
using Sovrant.Runtime.Conversation;

namespace Sovrant.Runtime.Permissions;

/// <summary>A plan the person is asked to approve before anything in it runs (Phase 152).</summary>
/// <param name="Steps">What would be done, one line each.</param>
public sealed record PlanRequest([property: JsonPropertyName("steps")] IReadOnlyList<string> Steps);

/// <summary>The person's answer to a <see cref="PlanRequest"/>. Approving covers the plan only: commands and folders still ask.</summary>
/// <param name="Approved">Whether to go ahead.</param>
/// <param name="Steps">The steps to do, as the person left them.</param>
public sealed record PlanAnswer(
    [property: JsonPropertyName("approved")] bool Approved,
    [property: JsonPropertyName("steps")] IReadOnlyList<string> Steps)
{
    /// <summary>The person said no.</summary>
    public static PlanAnswer Declined { get; } = new(false, []);
}

/// <summary>Asks the person about a plan.</summary>
public static class PlanApproval
{
    /// <summary>Asks and waits. Waiting doesn't use up the reply's own timeout. Null when there is nobody to ask.</summary>
    public static async Task<PlanAnswer?> AskAsync(IToolConfirmationHandler person, IReadOnlyList<string> steps, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(person);
        using var pause = RunDeadline.Current?.PauseForApproval();
        var answer = await person.RequestPlanAsync(new PlanRequest(steps), ct).ConfigureAwait(false);
        if (answer is null) return null;
        var left = PlanSteps.Clean(answer.Steps);
        return answer.Approved && left.Count > 0 ? new PlanAnswer(true, left) : PlanAnswer.Declined;
    }
}
