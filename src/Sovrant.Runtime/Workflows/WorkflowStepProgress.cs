using System.Globalization;
using System.Text.Json;
using Sovrant.Runtime.Storage;

namespace Sovrant.Runtime.Workflows;

public enum WorkflowStepState
{
    Running,
    Done,
    Failed,
    /// <summary>The run ended while the step was still working.</summary>
    Stopped,
}

/// <summary>How far one step of a workflow has come in its latest run.</summary>
/// <param name="State">Where the step stands.</param>
/// <param name="Took">How long it ran, once it has ended.</param>
public sealed record WorkflowStepProgress(WorkflowStepState State, TimeSpan? Took = null)
{
    /// <summary>The state in words, such as <c>Done · 1m 10s</c>.</summary>
    public string Text => Took is { } took ? $"{State} · {Duration(took)}" : State.ToString();

    /// <summary>
    /// Reads the latest run's trace. The result holds the steps that have started, by their index in the plan;
    /// it is empty for a workflow that has not run.
    /// </summary>
    public static async Task<IReadOnlyDictionary<int, WorkflowStepProgress>> LoadAsync(
        IRuntimeTraceStore traces, WorkflowStatus status, IReadOnlyList<WorkflowEvent> events, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(traces);
        ArgumentNullException.ThrowIfNull(events);

        var progress = new Dictionary<int, WorkflowStepProgress>();
        if (events.LastOrDefault(e => e.EventType == WorkflowEventTypes.RunStarted) is not { } run
            || RunIdOf(run) is not { } runId)
        {
            return progress;
        }

        var started = new Dictionary<int, DateTimeOffset>();
        foreach (var entry in await traces.LoadAsync(runId, ct).ConfigureAwait(false))
        {
            if (entry.StepIndex is not { } step) continue;
            switch (entry.EntryType)
            {
                case "step_started":
                    started[step] = entry.Timestamp;
                    progress[step] = new(status == WorkflowStatus.Running ? WorkflowStepState.Running : WorkflowStepState.Stopped);
                    break;
                case "step_completed" or "step_failed":
                    progress[step] = new(
                        entry.EntryType == "step_failed" ? WorkflowStepState.Failed : WorkflowStepState.Done,
                        started.TryGetValue(step, out var from) ? entry.Timestamp - from : null);
                    break;
            }
        }
        return progress;
    }

    private static string? RunIdOf(WorkflowEvent run)
    {
        try
        {
            using var payload = JsonDocument.Parse(run.PayloadJson);
            return payload.RootElement.TryGetProperty("runtime_run_id", out var id) ? id.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Duration(TimeSpan took) => took switch
    {
        { TotalSeconds: < 1 } => "under 1s",
        { TotalMinutes: < 1 } => string.Create(CultureInfo.InvariantCulture, $"{(int)took.TotalSeconds}s"),
        { TotalHours: < 1 } => string.Create(CultureInfo.InvariantCulture, $"{took.Minutes}m {took.Seconds}s"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{(int)took.TotalHours}h {took.Minutes}m"),
    };
}
