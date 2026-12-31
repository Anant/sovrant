using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sovrant.Api.Routing;
using Sovrant.Api.Types;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Engine;
using Sovrant.Runtime.Metrics;

namespace Sovrant.Runtime.Workflows;

/// <summary>
/// Phase 51 — LLM-backed <see cref="IWorkflowPlanner"/>. Asks a model
/// to decompose a mission goal into a multi-step <see cref="RuntimePlan"/>
/// instead of the single-step stub the <see cref="SimpleWorkflowPlanner"/>
/// produces. Falls back to the simple planner if the LLM call fails or
/// returns unparseable output so the mission layer never stalls on a
/// planning error.
///
/// The prompt asks the model to return a JSON array of step objects,
/// each with <c>intent</c>, <c>expected_outcome</c>, and optionally
/// <c>model_tier</c> ("high" / "standard" / "fast"). The planner
/// parses the array and builds a <see cref="RuntimePlan"/> with
/// contiguous indexes.
/// </summary>
public sealed partial class LlmWorkflowPlanner : IWorkflowPlanner
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "LlmWorkflowPlanner: LLM decomposition failed, falling back to simple planner: {Error}")]
    private static partial void LogFallback(ILogger logger, string error);

    private const int MaxTokens = 4096;

    private readonly ISmartRouter _router;
    private readonly SovrantConfig _config;
    private readonly CostModelLoggerFacade? _costs;
    private readonly SimpleWorkflowPlanner _fallback = new();
    private readonly ILogger<LlmWorkflowPlanner> _logger;

    public LlmWorkflowPlanner(
        ISmartRouter router,
        SovrantConfig config,
        ILogger<LlmWorkflowPlanner>? logger = null,
        CostModelLoggerFacade? costs = null)
    {
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _costs = costs;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<LlmWorkflowPlanner>.Instance;
    }

    public async Task<RuntimePlan> PlanAsync(Workflow mission, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mission);

        try
        {
            var steps = ParseSteps(await AskModelAsync(mission, ct).ConfigureAwait(false));
            if (steps.Count == 0)
                return await StandInAsync(mission, "its answer had no steps", ct).ConfigureAwait(false);

            return new RuntimePlan(
                Id: $"plan-{Guid.NewGuid():N}",
                PlanVersion: 1,
                Goal: mission.Goal,
                Steps: steps,
                CreatedAt: DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Nobody asked to stop: the model call hit its own timeout.
            return await StandInAsync(mission, "it did not answer in time", ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return await StandInAsync(mission, "its answer was not a list of steps", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await StandInAsync(mission, ex.Message, ct).ConfigureAwait(false);
        }
    }

    /// <summary>The goal as a one-step plan, marked with why there is no real one.</summary>
    private async Task<RuntimePlan> StandInAsync(Workflow mission, string why, CancellationToken ct)
    {
        LogFallback(_logger, why);
        var plan = await _fallback.PlanAsync(mission, ct).ConfigureAwait(false);
        return plan with { StandInReason = $"The model gave no plan, so this one only repeats your goal ({why.TrimEnd('.')})." };
    }

    /// <summary>
    /// One request on its own, with no tools and no earlier messages: a plan is only text for a person or
    /// the executor to act on. It uses the model of the surrounding <see cref="SessionContext"/>, which
    /// the caller sets to the workflow owner's choice, else the install default.
    /// </summary>
    private async Task<string> AskModelAsync(Workflow mission, CancellationToken ct)
    {
        var model = SessionContext.Current?.Model is { Length: > 0 } picked ? picked : _config.Model;
        var request = new MessagesRequest(model, MaxTokens, [InputMessage.UserText(BuildPrompt(mission))]) { Stream = true };
        var provider = await _router.RouteAsync(request, ct).ConfigureAwait(false);

        var text = new StringBuilder();
        int inputTokens = 0, outputTokens = 0;
        await foreach (var evt in provider.StreamAsync(request, ct).ConfigureAwait(false))
        {
            switch (evt)
            {
                case StreamEvent.MessageStart start:
                    inputTokens = start.Message.Usage.PromptTokens;
                    break;
                case StreamEvent.ContentBlockDelta { Delta: ContentBlockDelta.TextDelta delta }:
                    text.Append(delta.Text);
                    break;
                case StreamEvent.MessageDelta end:
                    if (end.Usage.PromptTokens > 0) inputTokens = end.Usage.PromptTokens;
                    outputTokens = end.Usage.OutputTokens;
                    break;
            }
        }
        _costs?.RecordTurn(mission.SessionId ?? mission.Id, model, inputTokens, outputTokens);

        return text.ToString().Trim();
    }

    private static string BuildPrompt(Workflow mission) =>
        $$"""
        You are a mission planner. Decompose the following goal into 2-8 concrete steps
        that an autonomous coding agent can execute sequentially. Each step should be
        small enough to complete in one tool-calling turn.

        Return ONLY a JSON array (no markdown fences, no commentary) where each element is:
        {"intent": "what to do", "expected_outcome": "what success looks like", "model_tier": "standard"}

        model_tier must be one of: "high" (reasoning-heavy), "standard" (normal), "fast" (mechanical).

        Workflow goal: {{mission.Goal}}
        """;

    private static List<RuntimeStep> ParseSteps(string rawJson)
    {
        // Strip markdown fences if the model wrapped the JSON.
        var json = rawJson;
        var fenceStart = json.IndexOf('[', StringComparison.Ordinal);
        var fenceEnd = json.LastIndexOf(']', StringComparison.Ordinal);
        if (fenceStart >= 0 && fenceEnd > fenceStart)
            json = json[fenceStart..(fenceEnd + 1)];

        using var doc = JsonDocument.Parse(json);
        var steps = new List<RuntimeStep>();
        var index = 0;

        foreach (var element in doc.RootElement.EnumerateArray())
        {
            var intent = element.TryGetProperty("intent", out var ip) ? ip.GetString() : null;
            var expected = element.TryGetProperty("expected_outcome", out var ep) ? ep.GetString() : null;
            if (string.IsNullOrWhiteSpace(intent)) continue;

            var tierText = element.TryGetProperty("model_tier", out var tp) ? tp.GetString() : "standard";
            var tier = tierText switch
            {
                "high" => RuntimeModelTier.High,
                "fast" => RuntimeModelTier.Fast,
                _ => RuntimeModelTier.Standard,
            };

            steps.Add(new RuntimeStep(
                Index: index++,
                Intent: intent!,
                ExpectedOutcome: expected ?? "step completed successfully",
                ModelTier: tier));
        }

        return steps;
    }
}
