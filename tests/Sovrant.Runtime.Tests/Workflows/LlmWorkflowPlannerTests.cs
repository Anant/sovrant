using System.Runtime.CompilerServices;
using Sovrant.Api;
using Sovrant.Api.Providers;
using Sovrant.Api.Routing;
using Sovrant.Api.Types;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Workflows;

namespace Sovrant.Runtime.Tests.Workflows;

public sealed class LlmWorkflowPlannerTests
{
    private const string TwoSteps = """[{"intent":"one","expected_outcome":"a"},{"intent":"two","expected_outcome":"b","model_tier":"fast"}]""";

    private static Workflow WorkflowFor(string goal) =>
        new($"workflow-{Guid.NewGuid():N}", goal, WorkflowStatus.AwaitingHuman, "{}", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private static LlmWorkflowPlanner PlannerFor(FakeProvider provider) =>
        new(new OneProvider(provider), new SovrantConfig { Model = "install-default" });

    [Fact]
    public async Task A_Usable_Answer_Becomes_The_Plan()
    {
        var plan = await PlannerFor(new FakeProvider { Answer = TwoSteps }).PlanAsync(WorkflowFor("goal"));

        Assert.Equal(["one", "two"], plan.Steps.Select(s => s.Intent));
        Assert.Null(plan.StandInReason);
    }

    [Fact]
    public async Task Each_Plan_Is_One_Request_Of_Its_Own_Without_Tools()
    {
        var provider = new FakeProvider { Answer = TwoSteps };
        var planner = PlannerFor(provider);

        await planner.PlanAsync(WorkflowFor("first goal"));
        await planner.PlanAsync(WorkflowFor("second goal"));

        Assert.Equal(2, provider.Requests.Count);
        Assert.All(provider.Requests, r => Assert.Null(r.Tools));
        var message = Assert.Single(provider.Requests[1].Messages);
        var text = Assert.IsType<InputContentBlock.TextBlock>(Assert.Single(message.Content)).Text;
        Assert.Contains("second goal", text, StringComparison.Ordinal);
        Assert.DoesNotContain("first goal", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Model_Of_The_Current_Context_Wins_Over_The_Install_Default()
    {
        var provider = new FakeProvider { Answer = TwoSteps };
        var planner = PlannerFor(provider);

        await planner.PlanAsync(WorkflowFor("goal"));
        using (SessionContext.Push(new SessionConfig { Model = "picked" }))
            await planner.PlanAsync(WorkflowFor("goal"));

        Assert.Equal(["install-default", "picked"], provider.Requests.Select(r => r.Model));
    }

    [Theory]
    [InlineData("not a plan", null, "not a list of steps")]
    [InlineData("[]", null, "no steps")]
    [InlineData("", "connection refused", "connection refused")]
    public async Task Without_A_Usable_Answer_The_Plan_Says_It_Is_A_Stand_In(string answer, string? error, string why)
    {
        var provider = new FakeProvider { Answer = answer, Error = error is null ? null : new HttpRequestException(error) };

        var plan = await PlannerFor(provider).PlanAsync(WorkflowFor("goal"));

        Assert.Equal("goal", Assert.Single(plan.Steps).Intent);
        Assert.Contains(why, plan.StandInReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Model_Timeout_Is_A_Stand_In_But_A_Callers_Cancel_Is_Not()
    {
        var planner = PlannerFor(new FakeProvider { Error = new TaskCanceledException() });
        Assert.NotNull((await planner.PlanAsync(WorkflowFor("goal"))).StandInReason);

        using var caller = new CancellationTokenSource();
        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => planner.PlanAsync(WorkflowFor("goal"), caller.Token));
    }

    [Fact]
    public void The_Reason_Is_Shown_Until_A_Person_Edits_The_Plan()
    {
        static WorkflowEvent Revised(string payload) => new(1, "w", WorkflowEventTypes.PlanRevised, payload, DateTimeOffset.UtcNow);
        var standIn = new Sovrant.Runtime.Engine.RuntimePlan("p", 1, "g", [], DateTimeOffset.UtcNow) { StandInReason = "why" };

        Assert.Equal("why", WorkflowPlanReview.StandInReason([Revised(WorkflowPlanReview.PlanRevisedPayload(standIn))]));
        Assert.Null(WorkflowPlanReview.StandInReason([Revised(WorkflowPlanReview.PlanRevisedPayload(standIn)), Revised("""{"edited":true}""")]));
        Assert.Null(WorkflowPlanReview.StandInReason([Revised(WorkflowPlanReview.PlanRevisedPayload(standIn with { StandInReason = null }))]));
    }

    private sealed class FakeProvider : ILlmProvider
    {
        public string Answer { get; init; } = "";
        public Exception? Error { get; init; }
        public List<MessagesRequest> Requests { get; } = [];
        public string Name => "fake";
        public Uri BaseUrl => new("http://localhost");
        public Task<Result<MessageResponse>> SendAsync(MessagesRequest req, CancellationToken ct = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<StreamEvent> StreamAsync(MessagesRequest req, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Add(req);
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            if (Error is not null) throw Error;
            yield return new StreamEvent.ContentBlockStart(0, new OutputContentBlock.TextBlock(""));
            yield return new StreamEvent.ContentBlockDelta(0, new ContentBlockDelta.TextDelta(Answer));
            yield return new StreamEvent.MessageStop();
        }
    }

    private sealed class OneProvider(ILlmProvider provider) : ISmartRouter
    {
        public bool IntentRoutingEnabled { get; set; }
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<ILlmProvider> RouteAsync(MessagesRequest req, CancellationToken ct = default) => Task.FromResult(provider);
        public Task RecordResultAsync(string providerName, bool success, double durationMs, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<ProviderStatus> GetStatus() => [];
        public Task PinProviderAsync(string? providerName, CancellationToken ct = default) => Task.CompletedTask;
        public Task<RoutingDecision> RouteWithIntentAsync(MessagesRequest req, CancellationToken ct = default) =>
            Task.FromResult(new RoutingDecision(provider, null, null, null));
    }
}
