using System.Text.Json;
using System.Text.Json.Nodes;
using AGUI.Abstractions;
using Sovrant.Runtime.Conversation;

namespace Sovrant.Server.AgUi;

/// <summary>
/// Phase 163: turns what the runtime does into AG-UI events. One instance serves one run, because AG-UI wants every
/// message and step that was opened to be closed before the run ends.
/// </summary>
internal sealed class AgUiMapper
{
    private readonly List<string> _openSteps = [];
    private string? _messageId;

    /// <summary>Events that other apps are not told about. A view is a screen only Sovrant's own apps can show.</summary>
    internal static IReadOnlySet<Type> Dropped { get; } = new HashSet<Type> { typeof(RuntimeEvent.ViewOffered) };

    /// <summary>What a run sends for one event. A failure is not here: it ends the run, see the route.</summary>
    internal IEnumerable<BaseEvent> Map(RuntimeEvent ev)
    {
        switch (ev)
        {
            case RuntimeEvent.TextChunk { Text.Length: > 0 } text:
                return Text(text.Text);
            case RuntimeEvent.TextChunk:
                return [];
            case RuntimeEvent.ToolUseRequested tool:
                return After(
                    new ToolCallStartEvent { ToolCallId = tool.ToolUseId, ToolCallName = tool.ToolName },
                    new ToolCallArgsEvent { ToolCallId = tool.ToolUseId, Delta = tool.Input.ValueKind == JsonValueKind.Undefined ? "{}" : tool.Input.GetRawText() },
                    new ToolCallEndEvent { ToolCallId = tool.ToolUseId });
            case RuntimeEvent.ToolResult result:
                return After(new ToolCallResultEvent { MessageId = NewId(), ToolCallId = result.ToolUseId, Content = result.Content, Role = "tool" });
            case RuntimeEvent.StepProgress step:
                return Step(step);
            case RuntimeEvent.PlanPresented plan:
                return After(Activity(plan.PlanId, "sovrant.plan", new JsonObject
                {
                    ["text"] = plan.FormattedPlan,
                    ["requiresApproval"] = plan.RequiresApproval,
                }));
            case RuntimeEvent.PlanUpdated updated:
                return After(Activity("sovrant-steps", "sovrant.steps", new JsonObject
                {
                    ["steps"] = new JsonArray([.. updated.Steps.Select(s => (JsonNode)new JsonObject
                    {
                        ["text"] = s.Text,
                        ["state"] = s.State.ToString(),
                    })]),
                }));
            case RuntimeEvent.ClarificationNeeded question:
                return Text(question.Question);
            case RuntimeEvent.TurnComplete:
                return Close();
            case RuntimeEvent.ModelSelected m:
                return Custom("model", new JsonObject { ["model"] = m.Model, ["provider"] = m.ProviderName, ["engine"] = m.Engine });
            case RuntimeEvent.TurnCost cost:
                return Custom("cost", new JsonObject { ["estimatedUsd"] = cost.EstimatedUsd, ["source"] = cost.Source });
            case RuntimeEvent.PermissionDenied denied:
                return Custom("permission_denied", new JsonObject { ["tool"] = denied.ToolName, ["reason"] = denied.Reason });
            case RuntimeEvent.HistoryCompacted compacted:
                return Custom("history_summarised", new JsonObject { ["messages"] = compacted.SummarisedMessages });
            case RuntimeEvent.AuthRequired auth:
                return Custom("sign_in_needed", new JsonObject { ["server"] = auth.ServerName, ["url"] = auth.AuthorizationUrl.ToString() });
            // Paths on the server's disk stay on the server.
            case RuntimeEvent.ArtifactWritten file:
                return Custom("file_saved", new JsonObject { ["format"] = file.Format, ["bytes"] = file.SizeBytes, ["url"] = file.AccessUrl?.ToString() });
            case RuntimeEvent.CodeChecks checks:
                return Custom("code_checks", new JsonObject { ["state"] = checks.State.ToString() });
            case RuntimeEvent.InstructionsFollowed followed:
                return Custom("instructions_followed", new JsonObject { ["file"] = followed.FileName });
            case RuntimeEvent.ReplyLimitReached limit:
                return Custom("reply_limit", new JsonObject { ["limit"] = limit.Limit });
            case RuntimeEvent.IntentNarrated intent:
                return Custom("intent", new JsonObject { ["text"] = intent.Narration });
            case RuntimeEvent.ToolGroupNeeded needed:
                return Custom("tool_group_needed", new JsonObject { ["group"] = needed.GroupId, ["name"] = needed.GroupName });
            case RuntimeEvent.PlanApproved approved:
                return Custom("plan_approved", new JsonObject { ["planId"] = approved.PlanId });
            case RuntimeEvent.PlanRejected rejected:
                return Custom("plan_rejected", new JsonObject { ["planId"] = rejected.PlanId });
            case RuntimeEvent.AgentSpawned spawned:
                return Custom("agent_started", new JsonObject { ["id"] = spawned.AgentId, ["name"] = spawned.AgentName, ["role"] = spawned.Role });
            case RuntimeEvent.AgentCompleted completed:
                return Custom("agent_finished", new JsonObject { ["id"] = completed.AgentId, ["name"] = completed.AgentName, ["output"] = completed.Output });
            case RuntimeEvent.AgentFailed failed:
                return Custom("agent_failed", new JsonObject { ["id"] = failed.AgentId, ["name"] = failed.AgentName, ["error"] = failed.Error });
            default:
                return [];
        }
    }

    /// <summary>Closes whatever is still open, before the run ends or pauses.</summary>
    internal IEnumerable<BaseEvent> Close()
    {
        var events = new List<BaseEvent>();
        CloseMessage(events);
        foreach (var step in _openSteps) events.Add(new StepFinishedEvent { StepName = step });
        _openSteps.Clear();
        return events;
    }

    private List<BaseEvent> Text(string delta)
    {
        var events = new List<BaseEvent>(2);
        if (_messageId is null)
        {
            _messageId = NewId();
            events.Add(new TextMessageStartEvent { MessageId = _messageId, Role = "assistant" });
        }
        events.Add(new TextMessageContentEvent { MessageId = _messageId, Delta = delta });
        return events;
    }

    private List<BaseEvent> After(params BaseEvent[] next)
    {
        var events = new List<BaseEvent>(next.Length + 1);
        CloseMessage(events);
        events.AddRange(next);
        return events;
    }

    private List<BaseEvent> Step(RuntimeEvent.StepProgress step)
    {
        var name = $"{step.Current}/{step.Total} {step.Intent}";
        var events = new List<BaseEvent>();
        if (step.Status is "completed" or "failed" or "skipped")
        {
            if (_openSteps.Remove(name)) events.Add(new StepFinishedEvent { StepName = name });
        }
        else if (!_openSteps.Contains(name))
        {
            _openSteps.Add(name);
            events.Add(new StepStartedEvent { StepName = name });
        }
        return events;
    }

    private void CloseMessage(List<BaseEvent> events)
    {
        if (_messageId is null) return;
        events.Add(new TextMessageEndEvent { MessageId = _messageId });
        _messageId = null;
    }

    private List<BaseEvent> Custom(string name, JsonObject value) =>
        After(new CustomEvent { Name = "sovrant." + name, Value = Element(value) });

    private static ActivitySnapshotEvent Activity(string id, string type, JsonObject content) =>
        new() { MessageId = id, ActivityType = type, Content = Element(content), Replace = true };

    private static JsonElement Element(JsonObject value)
    {
        using var document = JsonDocument.Parse(value.ToJsonString());
        return document.RootElement.Clone();
    }

    private static string NewId() => Guid.NewGuid().ToString("N");
}
