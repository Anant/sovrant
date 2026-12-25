using System.Text.Json;
using Sovrant.Api.Types;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Tools.PlanMode;

/// <summary>
/// Shows the person a plan and waits for their answer. Once they approve it, Plan mode ends and the
/// conversation returns to the mode in force before it.
/// </summary>
public sealed class ExitPlanModeTool : ITool
{
    private static readonly ToolDefinition s_definition = new(PlanSteps.ApprovalTool, CreateSchema())
    {
        Description =
            "Shows the person your plan as a list of steps and waits: they approve it, change the steps, or refuse. " +
            "Approval also ends Plan mode and restores write access. " +
            "Call it when you have a plan ready in Plan mode, or when the person asked to see a plan first.",
    };

    private readonly IPermissionModeAccessor _accessor;
    private readonly IToolConfirmationHandler _person;

    public ExitPlanModeTool(IPermissionModeAccessor accessor, IToolConfirmationHandler person)
    {
        _accessor = accessor;
        _person = person;
    }

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var steps = PlanSteps.Clean(ReadSteps(input));
        var inPlanMode = _accessor.Mode == PermissionMode.Plan;
        if (steps.Count == 0 && !inPlanMode)
            return $"Not in Plan mode (current: {_accessor.Mode}). No change made.";

        // The model may ask for the stricter Default, but can never pick a more permissive mode
        // than the one the person had.
        var before = PlanModeMemory.Recall(_accessor);
        var target = !inPlanMode ? _accessor.Mode
            : input.GetStringProp("permission_mode") == "Default" ? PermissionMode.Default
            : before ?? PermissionMode.Default;

        // DontAsk still asks about the big things, but work nobody watches has to go on. It is also the
        // Server's own default, where connected apps do have a person to ask.
        if (target != PermissionMode.BypassPermissions)
        {
            if (steps.Count == 0)
                return "Error: pass steps, the list of what you will do, so the person can approve the plan. Still in Plan mode.";

            var asked = steps;
            var answer = await PlanApproval.AskAsync(_person, steps, ct).ConfigureAwait(false);
            if (answer is null && target == PermissionMode.DontAsk)
                answer = new PlanAnswer(true, steps);
            if (answer is not { Approved: true })
            {
                return "The plan was not approved. Nothing in it was run"
                    + (inPlanMode ? ", and Plan mode is still on" : string.Empty)
                    + ". Don't do any of it. Ask what they would like instead.";
            }

            steps = answer.Steps;
            LeavePlanMode();
            return $"The plan is approved{(steps.SequenceEqual(asked) ? string.Empty : " after changing the steps")}. "
                + $"Permission mode is now: {_accessor.Mode}. Commands and new folders still ask.\n"
                + PlanSteps.Describe(steps)
                + "\n\nReport progress with TodoWrite, using these steps, as each one starts and ends.";
        }

        LeavePlanMode();
        return $"Exited Plan mode. Permission mode is now: {_accessor.Mode}."
            + (steps.Count > 0 ? "\n" + PlanSteps.Describe(steps) : string.Empty);

        void LeavePlanMode()
        {
            if (!inPlanMode) return;
            _accessor.Mode = target;
            PlanModeMemory.Forget(_accessor);
            if (before is null && SessionContext.Current is { } session)
                session.LeftPlanModeForReply = true;
        }
    }

    private static IEnumerable<string> ReadSteps(JsonElement input) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array
            ? steps.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.String).Select(s => s.GetString() ?? string.Empty)
            : [];

    private static JsonElement CreateSchema() => JsonDocument.Parse("""
        {
            "type": "object",
            "properties": {
                "steps": {
                    "type": "array",
                    "description": "What you will do, in order. One short line per step, in plain words.",
                    "items": {"type": "string"}
                },
                "permission_mode": {
                    "type": "string",
                    "description": "Pass Default to return to asking before changes. Otherwise the previous mode is restored.",
                    "enum": ["Default"]
                }
            },
            "required": ["steps"]
        }
        """).RootElement;
}
