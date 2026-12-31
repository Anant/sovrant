using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Api;
using Sovrant.Api.Providers;
using Sovrant.Api.Routing;
using Sovrant.Api.Types;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Conversation.Engines;
using Sovrant.Runtime.Metrics;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Tools;

namespace Sovrant.Runtime.Tests.Conversation;

/// <summary>The turn loop: live text, tool rounds, how a turn ends, and what stays in the conversation.</summary>
public class AgentLoopTests
{
    /// <summary>The engine these conversations run on; null for Sovrant's own.</summary>
    private protected virtual IAgentEngine? Engine => null;

    private Chat NewChat(params Reply[] replies) => new(Engine, replies);

    private const string Ask = "please read the files in this folder";

    // ── Live text ───────────────────────────────────────────────────────

    [Fact]
    public async Task Text_Is_Passed_On_While_The_Model_Is_Still_Writing()
    {
        var release = new TaskCompletionSource();
        var chat = NewChat(new Reply().Says("first").Waits(release.Task).Says(" second"));

        await using var events = chat.Runtime.RunTurnAsync(Ask).GetAsyncEnumerator();
        while (await events.MoveNextAsync() && events.Current is not RuntimeEvent.TextChunk) { }

        Assert.Equal("first", Assert.IsType<RuntimeEvent.TextChunk>(events.Current).Text);
        release.SetResult();
        while (await events.MoveNextAsync()) { }
        Assert.Equal("first second", chat.Store.Assistant.Single());
    }

    [Fact]
    public async Task A_Connection_Lost_Mid_Reply_Keeps_The_Text_And_Says_So_Without_Repeating_It()
    {
        var chat = NewChat(new Reply().Says("half an answer").Throws(new IOException("reset")), new Reply().Says("again"));

        var events = await chat.Send(Ask);

        Assert.Equal("half an answer", Text(events));
        Assert.Contains(ConversationRuntime.ConnectionLostError, Error(events), StringComparison.Ordinal);
        Assert.Single(chat.Provider.Requests);
        Assert.Equal("half an answer", chat.Store.Assistant.Single());
    }

    [Fact]
    public async Task A_Connection_Lost_Before_Any_Text_Is_Tried_Again()
    {
        var chat = NewChat(new Reply().Throws(new IOException("reset")), new Reply().Says("answer"));

        var events = await chat.Send(Ask);

        Assert.Equal("answer", Text(events));
        Assert.Null(Error(events));
    }

    [Fact]
    public async Task A_Provider_That_Takes_Too_Long_Is_An_Error_Not_A_Crash()
    {
        // What HttpClient throws when its own timeout passes: a cancellation nobody asked for.
        var chat = NewChat(new Reply().Throws(new TaskCanceledException("HttpClient.Timeout")));

        Assert.Contains(ConversationRuntime.ProviderTooSlowError, Error(await chat.Send(Ask)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("API error 503 (unknown): busy", true)]
    [InlineData("API error 429 (rate_limit): slow down", true)]
    [InlineData("API error 529 (overloaded_error): Overloaded", true)]
    [InlineData("Provider returned error 502: bad gateway", true)]
    [InlineData("API error 400 (invalid_request_error): max_tokens is above 1500", false)]
    [InlineData("API error 400 (invalid_request_error): the limit is 500 tokens", false)]
    public void Only_Passing_Errors_Are_Retried(string message, bool retried) =>
        Assert.Equal(retried, ConversationRuntime.IsRetryableError(message));

    // ── Plans ───────────────────────────────────────────────────────────

    [Fact]
    public async Task An_Approved_Plan_And_Its_Progress_Are_Sent_As_Steps()
    {
        var chat = NewChat(
            new Reply().Calls("ExitPlanMode", """{"steps":["Read the code","Fix it"]}"""),
            new Reply().Calls("TodoWrite", """{"todos":[{"content":"Read the code","status":"completed","note":"4 files"},{"content":"Fix it","status":"failed"}]}"""),
            new Reply().Says("done"));
        chat.Tools.Answer = (tool, _) => new(true, tool == "ExitPlanMode" ? "Approved.\n" + PlanSteps.Describe(["Read the code", "Fix it all"]) + "\n\nGo on." : "ok");

        var plans = (await chat.Send(Ask)).OfType<RuntimeEvent.PlanUpdated>().Select(p => p.Steps).ToList();

        Assert.Equal(2, plans.Count);
        Assert.Equal([new PlanStep("Read the code"), new PlanStep("Fix it all")], plans[0]); // As approved, not as asked.
        Assert.Equal([new PlanStep("Read the code", PlanStepState.Done, "4 files"), new PlanStep("Fix it", PlanStepState.Failed)], plans[1]);
    }

    [Fact]
    public async Task A_Plan_That_Was_Refused_Is_Not_Shown_As_Running()
    {
        var chat = NewChat(new Reply().Calls("ExitPlanMode", """{"steps":["Delete it"]}"""), new Reply().Says("ok"));
        chat.Tools.Answer = (_, _) => new(true, "The plan was not approved.");

        Assert.DoesNotContain(await chat.Send(Ask), e => e is RuntimeEvent.PlanUpdated);
    }

    // ── Tool rounds ─────────────────────────────────────────────────────

    [Fact]
    public async Task Using_One_Tool_Many_Times_In_A_Row_Is_Normal_Work()
    {
        var chat = NewChat([.. Enumerable.Range(1, 6).Select(i => new Reply().Calls("Read", $$"""{"file":"{{i}}.txt"}""")), new Reply().Says("done")]);

        var events = await chat.Send(Ask);

        Assert.Equal(6, chat.Tools.Calls.Count);
        Assert.Equal("done", Text(events));
    }

    [Fact]
    public async Task A_Model_Stuck_On_The_Same_Call_Is_Asked_To_Answer_With_What_It_Has()
    {
        var stuck = Enumerable.Range(0, 3).Select(_ => new Reply().Calls("Read", """{"file":"a.txt"}"""));
        var chat = NewChat([.. stuck, new Reply().Says("Here is what I found.")]);

        var events = await chat.Send(Ask);

        Assert.Equal(3, chat.Tools.Calls.Count);
        Assert.Equal("Here is what I found.", Text(events));
        Assert.Contains("Don't call any more tools", LastText(chat.Provider.Requests[^1]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Stuck_Model_That_Still_Gives_No_Answer_Is_Reported()
    {
        var chat = NewChat([.. Enumerable.Range(0, 5).Select(_ => new Reply().Calls("Read", """{"file":"a.txt"}"""))]);

        var events = await chat.Send(Ask);

        Assert.Equal(3, chat.Tools.Calls.Count);
        Assert.Contains("same tool call", Error(events), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repeating_A_Call_Whose_Result_Changes_Is_Not_Being_Stuck()
    {
        var chat = NewChat([.. Enumerable.Range(0, 5).Select(_ => new Reply().Calls("Status", "{}")), new Reply().Says("finished")]);
        var n = 0;
        chat.Tools.Answer = (_, _) => new ToolExecutionResult(true, $"{++n * 20}%");

        Assert.Equal("finished", Text(await chat.Send(Ask)));
        Assert.Equal(5, chat.Tools.Calls.Count);
    }

    [Fact]
    public async Task At_The_Round_Limit_The_Model_Answers_With_What_It_Has()
    {
        var chat = NewChat([.. Enumerable.Range(1, 20).Select(i => new Reply().Calls("Read", $$"""{"file":"{{i}}.txt"}""")), new Reply().Says("Twenty read, five left.")]);

        var events = await chat.Send(Ask);

        Assert.Equal(20, chat.Tools.Calls.Count);
        Assert.Equal("Twenty read, five left.", Text(events));
        Assert.Null(Error(events));
    }

    [Fact]
    public async Task A_Build_That_Fails_Again_After_An_Edit_Does_Not_End_The_Turn()
    {
        var chat = NewChat(
            new Reply().Calls("Build", "{}"), new Reply().Calls("Edit", """{"n":1}"""),
            new Reply().Calls("Build", "{}"), new Reply().Calls("Edit", """{"n":2}"""),
            new Reply().Says("fixed"));
        chat.Tools.Answer = (name, _) => name == "Build" ? new ToolExecutionResult(false, "error CS1002", IsError: true) : new ToolExecutionResult(true, "ok");

        Assert.Equal("fixed", Text(await chat.Send(Ask)));
    }

    [Fact]
    public async Task The_Same_Call_Failing_The_Same_Way_Twice_Running_Ends_The_Turn()
    {
        var chat = NewChat(new Reply().Calls("Build", "{}"), new Reply().Calls("Build", "{}"), new Reply().Says("never sent"));
        chat.Tools.Answer = (_, _) => new ToolExecutionResult(false, "no such project", IsError: true);

        Assert.Contains("no such project", Error(await chat.Send(Ask)), StringComparison.Ordinal);
        Assert.Equal(2, chat.Tools.Calls.Count);
    }

    [Theory]
    [InlineData("end_turn")] // "stop" on OpenAI-compatible servers
    [InlineData(null)]       // no finish reason at all
    public async Task Tool_Calls_Run_Whatever_The_Stop_Reason(string? stopReason)
    {
        var chat = NewChat(new Reply().Calls("Read", """{"file":"a.txt"}""").Stops(stopReason), new Reply().Says("done"));

        Assert.Equal("done", Text(await chat.Send(Ask)));
        Assert.Single(chat.Tools.Calls);
    }

    [Theory]
    [InlineData("""{"file":"a.txt","content":"half of the fi""")]
    [InlineData("")]
    public async Task A_Call_Cut_Off_In_The_Middle_Is_Not_Run_And_The_Model_Is_Told(string input)
    {
        var chat = NewChat(new Reply().Calls("Write", input).Stops("max_tokens"), new Reply().Says("done"));

        await chat.Send(Ask);

        Assert.Empty(chat.Tools.Calls);
        var result = Assert.IsType<InputContentBlock.ToolResultBlock>(chat.Provider.Requests[1].Messages[^1].Content[0]);
        Assert.True(result.IsError);
        Assert.Contains("was not run", Assert.IsType<ToolResultContentBlock.TextBlock>(result.Content[0]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Calls_Without_An_Id_Are_Still_Matched_To_Their_Results()
    {
        var chat = NewChat(new Reply().Calls("Read", """{"n":1}""", id: "").Calls("Read", """{"n":2}""", id: ""), new Reply().Says("done"));

        await chat.Send(Ask);

        var sent = chat.Provider.Requests[1].Messages;
        var calls = sent[^2].Content.OfType<InputContentBlock.ToolUseBlock>().Select(b => b.Id).ToList();
        Assert.Equal(2, calls.Where(id => id.Length > 0).Distinct().Count());
        Assert.Equal(calls, sent[^1].Content.OfType<InputContentBlock.ToolResultBlock>().Select(b => b.ToolUseId));
    }

    // ── What the person sees and what stays ─────────────────────────────

    [Fact]
    public async Task Text_Around_Tool_Calls_Is_Separate_Paragraphs()
    {
        var chat = NewChat(new Reply().Says("I'll read it.").Calls("Read", "{}"), new Reply().Says("It says hello."));

        Assert.Equal("I'll read it.\n\nIt says hello.", Text(await chat.Send(Ask)));
        Assert.Equal(["I'll read it.", "It says hello."], chat.Store.Assistant);
    }

    [Fact]
    public async Task A_Reply_Cut_Off_At_The_Length_Limit_Says_So()
    {
        var chat = NewChat(new Reply().Says("a long story").Stops("max_tokens"));

        Assert.EndsWith(ConversationRuntime.CutOffNote, Text(await chat.Send(Ask)), StringComparison.Ordinal);
        Assert.Equal("a long story", chat.Store.Assistant.Single());
    }

    [Fact]
    public async Task Stop_Keeps_The_Finished_Work_For_The_Next_Message()
    {
        using var stop = new CancellationTokenSource();
        var chat = NewChat(new Reply().Calls("Read", """{"file":"a.txt"}"""), new Reply().Waits(Task.Delay(Timeout.Infinite, stop.Token)), new Reply().Says("continuing"));
        chat.Provider.OnRequest = n => { if (n == 2) stop.CancelAfter(20); };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chat.Send(Ask, stop.Token));
        await chat.Send("continue");

        var sent = chat.Provider.Requests[^1].Messages;
        Assert.Equal(5, sent.Count); // request, call, result, note, "continue"
        Assert.Contains(Ask, FirstText(sent[0]), StringComparison.Ordinal);
        Assert.Equal(ConversationRuntime.StoppedNote, FirstText(sent[3]));
    }

    [Fact]
    public async Task Stop_During_The_Answer_Keeps_The_Text_That_Was_Shown()
    {
        using var stop = new CancellationTokenSource();
        var chat = NewChat(new Reply().Says("half").Waits(Task.Delay(Timeout.Infinite, stop.Token)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var ev in chat.Runtime.RunTurnAsync(Ask, stop.Token))
                if (ev is RuntimeEvent.TextChunk) await stop.CancelAsync();
        });

        Assert.Equal("half", chat.Store.Assistant.Single());
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task Stop_While_An_Approval_Waits_Is_Not_A_Refusal(bool stopped, int refusals)
    {
        using var stop = new CancellationTokenSource();
        var chat = NewChat(new Reply().Calls("Write", """{"file":"a.txt"}"""), new Reply().Says("ok"));
        chat.Tools.Answer = (_, _) =>
        {
            if (stopped) stop.Cancel();
            return new ToolExecutionResult(false, "Tool 'Write' was denied by the user.", IsError: true);
        };

        var events = new List<RuntimeEvent>();
        try
        {
            await foreach (var ev in chat.Runtime.RunTurnAsync(Ask, stop.Token))
                events.Add(ev);
        }
        catch (OperationCanceledException) when (stopped)
        {
        }

        Assert.Equal(refusals, events.OfType<RuntimeEvent.PermissionDenied>().Count());
    }

    [Fact]
    public async Task A_New_Message_Waits_Until_The_Stopped_Turn_Has_Ended()
    {
        var release = new TaskCompletionSource();
        var chat = NewChat(new Reply().Says("first").Waits(release.Task), new Reply().Says("second"));
        var firstShown = new TaskCompletionSource();
        var first = Task.Run(async () =>
        {
            await foreach (var ev in chat.Runtime.RunTurnAsync("one"))
                if (ev is RuntimeEvent.TextChunk) firstShown.TrySetResult();
        });
        await firstShown.Task;

        var second = chat.Send("two");
        await Task.Delay(50);
        Assert.False(second.IsCompleted);
        Assert.Single(chat.Provider.Requests);

        release.SetResult();
        await first;
        Assert.Equal("second", Text(await second));
        Assert.Equal(["first", "second"], chat.Store.Assistant);
    }

    // ── Usage ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Tokens_And_Cost_Cover_Every_Request_Of_The_Turn()
    {
        var chat = NewChat(new Reply().Calls("Read", """{"n":1}"""), new Reply().Calls("Read", """{"n":2}"""), new Reply().Says("done"));

        var events = await chat.Send(Ask);

        var done = Assert.Single(events.OfType<RuntimeEvent.TurnComplete>());
        Assert.Equal((300, 30), (done.InputTokens, done.OutputTokens)); // 100 in and 10 out for each request
        Assert.Equal((300, 30), chat.Store.Tokens);
        Assert.Single(events.OfType<RuntimeEvent.TurnCost>());
        Assert.Equal((300, 30), chat.Costs.Recorded.Single());
    }

    [Fact]
    public async Task A_Turn_That_Fails_Part_Way_Still_Records_What_It_Used()
    {
        var chat = NewChat(new Reply().Calls("Read", "{}"), new Reply().Throws(new InvalidOperationException("API error 400 (x): no")));

        await chat.Send(Ask);

        Assert.Equal((100, 10), chat.Costs.Recorded.Single());
    }

    // ── Which tools and model ───────────────────────────────────────────

    [Fact]
    public async Task A_Reopened_Conversation_That_Used_Tools_Is_Offered_Them_Again()
    {
        var chat = NewChat(new Reply().Says("ok"));
        chat.Store.Saved = [Entry("user", "read a.txt"), Entry("tool_result", "hello"), Entry("assistant", "It says hello. Shall I go on?")];
        await chat.Runtime.InitializeSessionAsync("s1");

        await chat.Send("yes");

        Assert.NotNull(chat.Provider.Requests[0].Tools);
    }

    [Fact]
    public void A_Config_Copy_For_Another_Model_Keeps_The_Provider_Off()
    {
        var config = new SovrantConfig { Model = "a" };
        config.DeactivateProvider("not enabled here");

        Assert.Equal("not enabled here", config.WithModel("b").InactiveProviderReason);
    }

    // ── Helpers ─────────────────────────────────────────────────────────

    private static SessionEntry Entry(string role, string content) => new(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, role, content);
    private static string Text(IEnumerable<RuntimeEvent> events) => string.Concat(events.OfType<RuntimeEvent.TextChunk>().Select(t => t.Text));
    private static string? Error(IEnumerable<RuntimeEvent> events) => events.OfType<RuntimeEvent.RuntimeError>().SingleOrDefault()?.Message;
    private static string FirstText(InputMessage m) => m.Content.OfType<InputContentBlock.TextBlock>().First().Text;
    private static string LastText(MessagesRequest r) => r.Messages[^1].Content.OfType<InputContentBlock.TextBlock>().Last().Text;

    /// <summary>A conversation with a scripted model.</summary>
    private sealed class Chat
    {
        public Chat(IAgentEngine? engine, params Reply[] replies)
        {
            Provider = new ScriptedProvider(replies);
            var registry = new InMemoryToolRegistry();
            registry.Register(new ToolDefinition("Read", JsonDocument.Parse("{}").RootElement), (_, _) => Task.FromResult("unused"));
            Runtime = new ConversationRuntime(Provider, Tools, registry, Store, new SovrantConfig { Model = "test-model" },
                NullLogger<ConversationRuntime>.Instance, costFacade: Costs.Facade,
                engines: engine is null ? null : new FixedEngine(engine));
        }

        public ScriptedProvider Provider { get; }
        public RecordingTools Tools { get; } = new();
        public RecordingStore Store { get; } = new();
        public RecordingCosts Costs { get; } = new();
        public ConversationRuntime Runtime { get; }

        public async Task<List<RuntimeEvent>> Send(string message, CancellationToken ct = default)
        {
            var events = new List<RuntimeEvent>();
            await foreach (var ev in Runtime.RunTurnAsync(message, ct))
                events.Add(ev);
            return events;
        }
    }

    /// <summary>One scripted reply of the model.</summary>
    internal sealed class Reply
    {
        private readonly List<Func<Task<StreamEvent?>>> _steps = [];
        private int _calls;
        private string? _stop;
        private bool _stopSet;

        public Reply Says(string text) => Then(() => new StreamEvent.ContentBlockDelta(0, new ContentBlockDelta.TextDelta(text)));
        public Reply Waits(Task until) { _steps.Add(async () => { await until; return null; }); return this; }
        public Reply Throws(Exception ex) { _steps.Add(() => throw ex); return this; }
        public Reply Stops(string? reason) { (_stop, _stopSet) = (reason, true); return this; }

        public Reply Calls(string tool, string input, string? id = null)
        {
            var index = ++_calls;
            Then(() => new StreamEvent.ContentBlockStart(index, new OutputContentBlock.ToolUseBlock(id ?? Guid.NewGuid().ToString("N"), tool, default)));
            return Then(() => new StreamEvent.ContentBlockDelta(index, new ContentBlockDelta.InputJsonDelta(input)));
        }

        private Reply Then(Func<StreamEvent> step) { _steps.Add(() => Task.FromResult<StreamEvent?>(step())); return this; }

        public async IAsyncEnumerable<StreamEvent> Stream()
        {
            foreach (var step in _steps)
                if (await step() is { } ev) yield return ev;
            yield return new StreamEvent.MessageDelta(new MessageDelta(_stopSet ? _stop : _calls > 0 ? "tool_use" : "end_turn", null), new Usage(InputTokens: 100, OutputTokens: 10));
        }
    }

    internal sealed class ScriptedProvider(params Reply[] replies) : ILlmProvider, ISmartRouter
    {
        public List<MessagesRequest> Requests { get; } = [];
        public Action<int>? OnRequest { get; set; }
        public string Name => "fake";
        public Uri BaseUrl => new("http://localhost");

        public async IAsyncEnumerable<StreamEvent> StreamAsync(MessagesRequest req, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Requests.Add(req);
            OnRequest?.Invoke(Requests.Count);
            await foreach (var ev in replies[Requests.Count - 1].Stream())
                yield return ev;
        }

        public Task<Result<MessageResponse>> SendAsync(MessagesRequest req, CancellationToken ct = default) => throw new NotSupportedException();
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<ILlmProvider> RouteAsync(MessagesRequest req, CancellationToken ct = default) => Task.FromResult<ILlmProvider>(this);
        public Task RecordResultAsync(string providerName, bool success, double durationMs, CancellationToken ct = default) => Task.CompletedTask;
        public IReadOnlyList<ProviderStatus> GetStatus() => [];
        public Task PinProviderAsync(string? providerName, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class RecordingTools : IToolExecutor
    {
        public List<(string Name, string Input)> Calls { get; } = [];
        public Func<string, string, ToolExecutionResult> Answer { get; set; } = (_, input) => new ToolExecutionResult(true, "contents of " + input);

        public Task<ToolExecutionResult> ExecuteAsync(string toolName, JsonElement input, CancellationToken ct = default)
        {
            Calls.Add((toolName, input.GetRawText()));
            return Task.FromResult(Answer(toolName, input.GetRawText()));
        }
    }

    private sealed class RecordingStore : ToolCountCapTests.InMemorySessionStore
    {
        public IReadOnlyList<SessionEntry> Saved { get; set; } = [];
        public List<string> Assistant { get; } = [];
        public (int Input, int Output) Tokens { get; private set; }

        public override Task AppendAsync(string sessionId, SessionEntry entry, string? ownerUserId = null, CancellationToken ct = default)
        {
            if (entry.Role == "assistant") Assistant.Add(entry.Content);
            Tokens = (Tokens.Input + entry.InputTokens, Tokens.Output + entry.OutputTokens);
            return Task.CompletedTask;
        }

        public override Task<IReadOnlyList<SessionEntry>> LoadAsync(string sessionId, string? ownerUserId = null, CancellationToken ct = default) =>
            Task.FromResult(Saved);
    }

    private sealed class RecordingCosts : ICostModel
    {
        public RecordingCosts() => Facade = new CostModelLoggerFacade(this, new CostMetricsLogger(
            NullLogger<CostMetricsLogger>.Instance, Path.Combine(Path.GetTempPath(), $"cost-{Guid.NewGuid():N}.jsonl")));
        public CostModelLoggerFacade Facade { get; }
        public List<(long Input, long Output)> Recorded { get; } = [];

        public decimal? EstimateCost(string model, long inputTokens, long outputTokens, CostHints? hints = null)
        {
            Recorded.Add((inputTokens, outputTokens));
            return 0.01m;
        }
    }
}

/// <summary>Every rule of the agent loop holds on Microsoft Agent Framework too (Phase 164).</summary>
public sealed class AgentLoopOnMicrosoftEngineTests : AgentLoopTests
{
    private protected override IAgentEngine? Engine { get; } = new Sovrant.Engine.Microsoft.MicrosoftAgentEngine();
}

/// <summary>Runs every conversation on one engine.</summary>
internal sealed class FixedEngine(IAgentEngine? engine, string id = AgentEngines.Microsoft) : IAgentEngineSelector
{
    public List<(string Session, string Engine)> Kept { get; } = [];
    public Task<string> SelectAsync(string sessionId, bool isNew, CancellationToken ct = default) => Task.FromResult(id);
    public IAgentEngine? Find(string id) => engine;

    public Task KeepAsync(string sessionId, string id, string? ownerUserId = null, CancellationToken ct = default)
    {
        Kept.Add((sessionId, id));
        return Task.CompletedTask;
    }
}
