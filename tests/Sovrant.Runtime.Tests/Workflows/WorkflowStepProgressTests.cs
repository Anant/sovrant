using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workflows;

namespace Sovrant.Runtime.Tests.Workflows;

/// <summary>Phase 152: how far each step of a workflow has come, read from its latest run.</summary>
public sealed class WorkflowStepProgressTests
{
    private static readonly DateTimeOffset s_start = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Reads_The_Latest_Run()
    {
        var traces = new FakeTraces(
            Entry("run-1", 0, "step_failed", 0),
            Entry("run-2", 0, "step_started", 0), Entry("run-2", 0, "step_completed", 70),
            Entry("run-2", 1, "step_started", 71), Entry("run-2", 1, "step_failed", 75), Entry("run-2", 1, "step_started", 76));

        var progress = await WorkflowStepProgress.LoadAsync(traces, WorkflowStatus.Running, [Run("run-1"), Run("run-2")]);

        Assert.Equal("Done · 1m 10s", progress[0].Text);
        Assert.Equal(WorkflowStepState.Running, progress[1].State); // trying again
        Assert.Equal(2, progress.Count);
    }

    [Fact]
    public async Task A_Step_Left_Open_By_A_Run_That_Ended_Is_Stopped()
    {
        var progress = await WorkflowStepProgress.LoadAsync(
            new FakeTraces(Entry("run-1", 0, "step_started", 0)), WorkflowStatus.Cancelled, [Run("run-1")]);

        Assert.Equal("Stopped", progress[0].Text);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("not json")]
    public async Task Without_A_Known_Run_No_Step_Has_Started(string payload)
    {
        var traces = new FakeTraces(Entry("run-1", 0, "step_started", 0));

        Assert.Empty(await WorkflowStepProgress.LoadAsync(traces, WorkflowStatus.AwaitingHuman, []));
        Assert.Empty(await WorkflowStepProgress.LoadAsync(
            traces, WorkflowStatus.Running, [new WorkflowEvent(1, "w", WorkflowEventTypes.RunStarted, payload, s_start)]));
    }

    private static WorkflowEvent Run(string id) =>
        new(1, "w", WorkflowEventTypes.RunStarted, $$"""{"runtime_run_id":"{{id}}"}""", s_start);

    private static RuntimeTraceEntry Entry(string run, int step, string type, int seconds) =>
        new(run, "plan", 1, step, type, "{}", s_start.AddSeconds(seconds));

    private sealed class FakeTraces(params RuntimeTraceEntry[] entries) : IRuntimeTraceStore
    {
        public Task AppendAsync(RuntimeTraceEntry entry, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<RuntimeTraceEntry>> LoadAsync(string runtimeRunId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RuntimeTraceEntry>>([.. entries.Where(e => e.RuntimeRunId == runtimeRunId)]);

        public Task<IReadOnlyList<string>> ListInFlightRunsAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<int> DeleteRunAsync(string runtimeRunId, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
