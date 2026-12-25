using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Api;
using Sovrant.Api.Config;
using Sovrant.Api.Providers;
using Sovrant.Api.Routing;
using Sovrant.Api.Types;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Tools;

namespace Sovrant.Runtime.Tests.Conversation;

/// <summary>Phase 158 — a chat uses the chat defaults of the person whose chat it is, and nobody else's.</summary>
public sealed class ChatDefaultsInAChatTests
{
    private readonly CapturingProvider _provider = new();

    private ConversationRuntime Runtime(IIntentGate? gate = null) => new(
        router: new Router(_provider),
        toolExecutor: new ToolCountCapTests.StubToolExecutor(),
        toolRegistry: Tools(),
        sessionStore: new ToolCountCapTests.InMemorySessionStore(),
        config: new SovrantConfig { Model = "m", MaxTokens = 9000 },
        logger: NullLogger<ConversationRuntime>.Instance,
        intentGate: gate);

    private static InMemoryToolRegistry Tools()
    {
        var registry = new InMemoryToolRegistry();
        registry.Register(new ToolDefinition("Read", JsonDocument.Parse("{}").RootElement), (_, _) => Task.FromResult(""));
        return registry;
    }

    private static async Task<List<RuntimeEvent>> SayAsync(ConversationRuntime runtime, string text, ChatDefaults? defaults = null)
    {
        var session = new SessionConfig();
        defaults?.ApplyTo(session);
        using var _ = SessionContext.Push(session);
        var events = new List<RuntimeEvent>();
        await foreach (var e in runtime.RunTurnAsync(text)) events.Add(e);
        return events;
    }

    [Fact]
    public async Task MaxTokensAndWebSearch_ComeFromTheChat_AndDontLeakIntoTheNext()
    {
        await SayAsync(Runtime(), "hello", new ChatDefaults(4096, WebSearchBackend.Off, true));
        Assert.Equal(4096, _provider.Last!.MaxTokens);
        Assert.Equal(WebSearchBackend.Off, _provider.Last.WebSearch);

        await SayAsync(Runtime(), "hello");
        Assert.Equal(9000, _provider.Last.MaxTokens);
        Assert.Null(_provider.Last.WebSearch);
    }

    [Fact]
    public async Task CheckWhatYouAskFor_On_AsksWithoutCallingTheModel()
    {
        var runtime = Runtime(new UnclearGate());
        var events = await SayAsync(runtime, "test", new ChatDefaults(null, null, IntentCheck: true));

        Assert.Equal("Which test?", Assert.Single(events.OfType<RuntimeEvent.ClarificationNeeded>()).Question);
        Assert.Single(events.OfType<RuntimeEvent.TurnComplete>());
        Assert.Empty(events.OfType<RuntimeEvent.TextChunk>());
        Assert.Null(_provider.Last);

        // The answer goes to the model, with the question before it, and isn't questioned again.
        events = await SayAsync(runtime, "run", new ChatDefaults(null, null, IntentCheck: true));

        Assert.Empty(events.OfType<RuntimeEvent.ClarificationNeeded>());
        Assert.Equal(3, _provider.Last!.Messages.Count);
    }

    [Fact]
    public async Task CheckWhatYouAskFor_Off_SendsItOnWithTheTools()
    {
        var events = await SayAsync(Runtime(new UnclearGate()), "test", new ChatDefaults(null, null, IntentCheck: false));

        Assert.Empty(events.OfType<RuntimeEvent.ClarificationNeeded>());
        Assert.NotEmpty(_provider.Last!.Tools ?? []);
    }

    [Fact]
    public async Task TheModelIsToldAboutCharts_OnlyWhereTheyCanBeDrawn()
    {
        await SayAsync(Runtime(), "hello", new ChatDefaults(null, null, IntentCheck: false));
        Assert.Contains(ChartPrompt.Text, _provider.Last!.System, StringComparison.Ordinal);
        Assert.Contains(FormPrompt.Text, _provider.Last.System, StringComparison.Ordinal);
        Assert.Contains(FollowUpPrompt.Text, _provider.Last.System, StringComparison.Ordinal);

        await SayAsync(Runtime(), "hello", new ChatDefaults(null, null, IntentCheck: false, Charts: false));
        Assert.DoesNotContain("## Charts", _provider.Last.System, StringComparison.Ordinal);
        Assert.DoesNotContain("## Forms", _provider.Last.System, StringComparison.Ordinal);
        Assert.DoesNotContain("## Follow-up", _provider.Last.System, StringComparison.Ordinal);

        // A surface that sets no defaults, such as the command line, only prints text.
        await SayAsync(Runtime(), "hello");
        Assert.DoesNotContain("## Charts", _provider.Last.System, StringComparison.Ordinal);
        Assert.DoesNotContain("## Forms", _provider.Last.System, StringComparison.Ordinal);
        Assert.DoesNotContain("## Follow-up", _provider.Last.System, StringComparison.Ordinal);
    }

    private sealed class UnclearGate : IIntentGate
    {
        public Task<IntentGateResult> ClassifyAsync(string message, int conversationDepth, CancellationToken ct = default) =>
            Task.FromResult(new IntentGateResult(IntentClass.TestGeneration, 0f, RequiresTools: false, NeedsClarification: true, SuggestedClarification: "Which test?"));
    }

    private sealed class CapturingProvider : ILlmProvider
    {
        public string Name => "fake";
        public Uri BaseUrl => new("http://localhost");
        public MessagesRequest? Last { get; private set; }

        public Task<Result<MessageResponse>> SendAsync(MessagesRequest req, CancellationToken ct = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<StreamEvent> StreamAsync(MessagesRequest req, [EnumeratorCancellation] CancellationToken ct = default)
        {
            Last = req;
            yield return new StreamEvent.MessageStart(new MessageResponse("m1", "message", "assistant", [], req.Model, new Usage(InputTokens: 1)));
            yield return new StreamEvent.ContentBlockStart(0, new OutputContentBlock.TextBlock(""));
            yield return new StreamEvent.ContentBlockDelta(0, new ContentBlockDelta.TextDelta("ok"));
            yield return new StreamEvent.ContentBlockStop(0);
            yield return new StreamEvent.MessageDelta(new Sovrant.Api.Types.MessageDelta("end_turn", null), new Usage(InputTokens: 1, OutputTokens: 1));
            yield return new StreamEvent.MessageStop();
            await Task.CompletedTask;
        }
    }

    private sealed class Router(ILlmProvider provider) : ISmartRouter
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
