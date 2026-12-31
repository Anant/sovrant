using System.Globalization;
using System.Text;
using Sovrant.Runtime.Engine;
using Sovrant.Runtime.Workflows;

namespace Sovrant.Rendering;

/// <summary>Draws a workflow's saved steps and how far each has come (Phase 152). No model is involved.</summary>
public static class WorkflowDiagram
{
    /// <param name="steps">The saved plan's steps, in the order they run.</param>
    /// <param name="progress">How far each step has come, by its index; a step that isn't in it has not started.</param>
    public static Diagram Draw(IReadOnlyList<RuntimeStep> steps, IReadOnlyDictionary<int, WorkflowStepProgress> progress)
    {
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(progress);
        return DiagramDrawer.Draw(colors => Source(steps, progress, colors), styling: null, (_, _) => Describe(steps, progress));
    }

    private static string Source(
        IReadOnlyList<RuntimeStep> steps, IReadOnlyDictionary<int, WorkflowStepProgress> progress, DiagramColors colors)
    {
        var source = new StringBuilder("flowchart TD\n");
        source.Append(CultureInfo.InvariantCulture, $"  classDef running stroke:{colors.Running},stroke-width:2px\n");
        source.Append(CultureInfo.InvariantCulture, $"  classDef done stroke:{colors.Done},stroke-width:2px\n");
        source.Append(CultureInfo.InvariantCulture, $"  classDef failed stroke:{colors.Failed},stroke-width:2px\n");
        for (var i = 0; i < steps.Count; i++)
        {
            var now = progress.GetValueOrDefault(steps[i].Index);
            source.Append(CultureInfo.InvariantCulture, $"  s{i}[\"{DiagramDrawer.Label($"{i + 1}. {steps[i].Intent}", lineLength: 36, mostLines: 3)}");
            if (now is not null) source.Append(CultureInfo.InvariantCulture, $"<br/>{now.Text}");
            source.Append("\"]");
            source.Append(now?.State switch
            {
                WorkflowStepState.Running => ":::running",
                WorkflowStepState.Done => ":::done",
                WorkflowStepState.Failed => ":::failed",
                _ => string.Empty,
            });
            source.Append('\n');
            if (i > 0) source.Append(CultureInfo.InvariantCulture, $"  s{i - 1} --> s{i}\n");
        }
        return source.ToString();
    }

    private static string Describe(IReadOnlyList<RuntimeStep> steps, IReadOnlyDictionary<int, WorkflowStepProgress> progress) =>
        string.Join(' ', steps.Select((step, i) =>
            $"Step {i + 1}, {step.Intent.TrimEnd('.', ' ')}: {(progress.GetValueOrDefault(step.Index)?.Text ?? "Not started")}."));
}
