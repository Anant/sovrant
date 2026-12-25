using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sovrant.Runtime.Conversation;

/// <summary>How far one step of a plan is.</summary>
public enum PlanStepState
{
    /// <summary>Not started.</summary>
    Waiting,
    /// <summary>Being worked on.</summary>
    Running,
    /// <summary>Finished.</summary>
    Done,
    /// <summary>Tried, and did not work.</summary>
    Failed,
}

/// <summary>One step of the plan a reply works through (Phase 152).</summary>
/// <param name="Text">What the step does.</param>
/// <param name="State">How far it is.</param>
/// <param name="Note">A few words shown beside it, such as "4 files".</param>
public sealed record PlanStep(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("state"), JsonConverter(typeof(JsonStringEnumConverter<PlanStepState>))] PlanStepState State = PlanStepState.Waiting,
    [property: JsonPropertyName("note"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note = null);

/// <summary>
/// Reads the plan a reply works through from the two tools that carry it: <c>ExitPlanMode</c>, once the person
/// approved the steps, and <c>TodoWrite</c>, as they progress.
/// </summary>
public static class PlanSteps
{
    /// <summary>The tool that shows a plan to the person and waits for the answer.</summary>
    public const string ApprovalTool = "ExitPlanMode";

    /// <summary>The tool the model reports its progress with.</summary>
    public const string ProgressTool = "TodoWrite";

    /// <summary>The most steps a plan can have.</summary>
    public const int MaxSteps = 30;

    /// <summary>The longest text a step can have.</summary>
    public const int MaxStepLength = 300;

    private const string ListStart = "Steps to do, in this order:";

    /// <summary>Steps as they are shown and sent on: one line each, no empty ones, within the limits.</summary>
    public static IReadOnlyList<string> Clean(IEnumerable<string>? steps) =>
        [.. (steps ?? []).Select(OneLine).Where(s => s.Length > 0).Take(MaxSteps)];

    /// <summary>The approved steps as the model reads them. <see cref="After"/> reads them back.</summary>
    public static string Describe(IReadOnlyList<string> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        var sb = new StringBuilder(ListStart);
        for (var i = 0; i < steps.Count; i++)
            sb.Append(CultureInfo.InvariantCulture, $"\n{i + 1}. {steps[i]}");
        return sb.ToString();
    }

    /// <summary>The plan as it stands after a tool ran, or null when that tool says nothing about it.</summary>
    public static IReadOnlyList<PlanStep>? After(string toolName, JsonElement input, string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return toolName switch
        {
            ApprovalTool => Approved(output) is { Count: > 0 } steps ? [.. steps.Select(s => new PlanStep(s))] : null,
            ProgressTool => FromTodos(input),
            _ => null,
        };
    }

    /// <summary>The steps in an approval's result, or none when the plan was not approved.</summary>
    internal static IReadOnlyList<string> Approved(string output)
    {
        var start = output.IndexOf(ListStart, StringComparison.Ordinal);
        if (start < 0) return [];
        return [.. output[(start + ListStart.Length)..].Split('\n').Skip(1)
            .TakeWhile(line => line.Length > 0 && char.IsAsciiDigit(line[0]))
            .Select(line => line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..])];
    }

    private static List<PlanStep>? FromTodos(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty("todos", out var todos) || todos.ValueKind != JsonValueKind.Array)
            return null;

        var steps = new List<PlanStep>();
        foreach (var todo in todos.EnumerateArray())
        {
            if (Text(todo, "content") is not { Length: > 0 } text) continue;
            var state = Text(todo, "status") switch
            {
                "in_progress" => PlanStepState.Running,
                "completed" => PlanStepState.Done,
                "failed" => PlanStepState.Failed,
                _ => PlanStepState.Waiting,
            };
            steps.Add(new PlanStep(text, state, Text(todo, "note") is { Length: > 0 } note ? note : null));
            if (steps.Count == MaxSteps) break;
        }

        return steps;
    }

    private static string Text(JsonElement todo, string name) =>
        todo.ValueKind == JsonValueKind.Object && todo.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? OneLine(value.GetString())
            : string.Empty;

    private static string OneLine(string? text)
    {
        var line = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= MaxStepLength ? line : string.Concat(line.AsSpan(0, MaxStepLength - 1), "…");
    }
}
