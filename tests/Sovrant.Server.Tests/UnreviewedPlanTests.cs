using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Engine;
using Sovrant.Runtime.Workflows;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Server.Tests;

/// <summary>
/// Phase 162 — "Generate plan first" promises that a person reviews the plan before anything runs.
/// These run the real scheduler, planning service and workflow executor together; only the planner
/// and the engine (the parts that call a model) are fakes.
/// </summary>
// Both classes set the workflow poll settings in the process's environment, so they take turns.
[Collection("workflow-environment")]
public sealed class UnreviewedPlanTests : IClassFixture<SovrantWebAppFactory>
{
    private const string Owner = "unreviewed-plan-owner";
    private readonly IWorkflowStore _store;
    private readonly IWorkspaceSettingsStore _settings;
    private readonly WorkflowSessionNotifier _notifier;
    private readonly RecordingEngine _engine = new();

    public UnreviewedPlanTests(SovrantWebAppFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _store = factory.Services.GetRequiredService<IWorkflowStore>();
        _settings = factory.Services.GetRequiredService<IWorkspaceSettingsStore>();
        _notifier = factory.Services.GetRequiredService<WorkflowSessionNotifier>();
    }

    [Fact]
    public async Task A_Workflow_Whose_Planning_Failed_Is_Not_Run()
    {
        var goal = NewGoal();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Planning((_, _) => throw new InvalidOperationException("model offline")).GenerateAsync(goal, ownerUserId: Owner));

        await RunSchedulerPastAsync(NewGoal());

        Assert.DoesNotContain(goal, _engine.Executed);
    }

    [Fact]
    public async Task A_Workflow_Whose_Planning_Was_Cancelled_Is_Not_Run()
    {
        var goal = NewGoal();
        using var caller = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Planning(async (_, ct) =>
        {
            await caller.CancelAsync();
            ct.ThrowIfCancellationRequested();
            throw new InvalidOperationException("unreachable");
        }).GenerateAsync(goal, ownerUserId: Owner, ct: caller.Token));

        await RunSchedulerPastAsync(NewGoal());

        Assert.DoesNotContain(goal, _engine.Executed);
    }

    [Fact]
    public async Task A_Workflow_Is_Not_Run_While_Its_Plan_Is_Still_Being_Written()
    {
        var goal = NewGoal();
        var planReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generating = Planning(async (w, _) =>
        {
            await planReady.Task;
            return OneStepPlan(w);
        }).GenerateAsync(goal, ownerUserId: Owner);

        await RunSchedulerPastAsync(NewGoal());
        planReady.SetResult();
        var workflow = await generating;

        Assert.DoesNotContain(goal, _engine.Executed);
        Assert.Equal(WorkflowStatus.AwaitingHuman, workflow.Status);
    }

    private static string NewGoal() => $"goal {Guid.NewGuid():N}";

    private WorkflowPlanningService Planning(Func<Workflow, CancellationToken, Task<RuntimePlan>> plan) =>
        new(_store, new DelegatePlanner(plan), _notifier);

    /// <summary>
    /// Runs the scheduler until it has run <paramref name="controlGoal"/>, a workflow created to run
    /// straight away. That proves a full tick happened after everything the test set up before it.
    /// </summary>
    private async Task RunSchedulerPastAsync(string controlGoal)
    {
        var executor = new LlmWorkflowExecutor(
            _store, new SimpleWorkflowPlanner(), _engine, new AllStepsSucceededGate(), _notifier);
        await _store.CreateAsync(controlGoal, ownerUserId: Owner);

        Environment.SetEnvironmentVariable("SOVRANT_WORKFLOW_POLL_SECONDS", "1");
        WorkflowSchedulerService? service = null;
        try
        {
            service = new WorkflowSchedulerService(_store, executor, _settings, NullLogger<WorkflowSchedulerService>.Instance);
            await service.StartAsync(CancellationToken.None);
            for (var i = 0; i < 100 && !_engine.Executed.Contains(controlGoal); i++)
                await Task.Delay(100);
        }
        finally
        {
            // Waits for the tick in progress, so every workflow it picked up has been run by now.
            if (service is not null)
                await service.StopAsync(CancellationToken.None);
            service?.Dispose();
            Environment.SetEnvironmentVariable("SOVRANT_WORKFLOW_POLL_SECONDS", null);
        }

        Assert.Contains(controlGoal, _engine.Executed);
    }

    private static RuntimePlan OneStepPlan(Workflow workflow) =>
        new($"plan-{Guid.NewGuid():N}", 1, workflow.Goal,
            [new RuntimeStep(0, workflow.Goal, "done", RuntimeModelTier.Standard)], DateTimeOffset.UtcNow);

    private sealed class DelegatePlanner(Func<Workflow, CancellationToken, Task<RuntimePlan>> plan) : IWorkflowPlanner
    {
        public Task<RuntimePlan> PlanAsync(Workflow mission, CancellationToken ct = default) => plan(mission, ct);
    }

    /// <summary>Records the goal of every plan it is asked to carry out.</summary>
    private sealed class RecordingEngine : IExecutor
    {
        public ConcurrentBag<string> Executed { get; } = [];

        public Task<ExecutionResult> ExecuteAsync(
            RuntimePlan plan, EngineRunContext runContext, Replanner replanner, CancellationToken ct = default)
        {
            Executed.Add(plan.Goal);
            var now = DateTimeOffset.UtcNow;
            return Task.FromResult(new ExecutionResult(plan,
                [new StepOutcome(0, StepStatus.Succeeded, "done", null, true, now, now)],
                0, ExecutionTerminalState.Completed));
        }
    }
}
