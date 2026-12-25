using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Api.Types;
using Sovrant.Engine.Microsoft;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Conversation.Engines;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Tools;
using Sovrant.Runtime.Workspaces;
using static Sovrant.Runtime.Tests.Conversation.AgentLoopTests;

namespace Sovrant.Runtime.Tests.Conversation;

/// <summary>Which engine a chat runs on, and what an engine other than Sovrant's own may and may not do (Phase 164).</summary>
public sealed class AgentEngineTests
{
    private readonly ToolCountCapTests.InMemorySessionStore _store = new();
    private readonly Executor _tools = new();

    [Fact]
    public async Task The_Reply_Names_The_Engine_And_The_Chat_Keeps_It()
    {
        var engines = new FixedEngine(new MicrosoftAgentEngine());
        var runtime = Runtime(engines, new Reply().Says("one"), new Reply().Says("two"));

        Assert.Equal("Microsoft Agent Framework", (await Send(runtime)).OfType<RuntimeEvent.ModelSelected>().Single().Engine);
        await Send(runtime);

        Assert.Equal([(runtime.SessionId, AgentEngines.Microsoft)], engines.Kept); // saved once, on the first turn
    }

    [Fact]
    public async Task An_Engine_That_Cannot_Start_Sends_And_Saves_Nothing_And_Can_Be_Tried_Again()
    {
        var engine = new FlakyEngine();
        var model = new ScriptedProvider(new Reply().Says("hello"));
        var runtime = Runtime(new FixedEngine(engine), model);

        var failed = Assert.IsType<RuntimeEvent.EngineUnavailable>(Assert.Single(await Send(runtime)));
        Assert.Equal("Flaky", failed.Engine);
        Assert.Empty(model.Requests);
        Assert.Empty(await _store.LoadAsync(runtime.SessionId));

        engine.Works = true;
        Assert.Contains(await Send(runtime), e => e is RuntimeEvent.TextChunk { Text: "hello" });
    }

    [Fact]
    public async Task An_Engine_That_Is_Not_In_This_App_Is_Never_Replaced_Silently()
    {
        var events = await Send(Runtime(new FixedEngine(null), new Reply().Says("hello")));

        Assert.IsType<RuntimeEvent.EngineUnavailable>(Assert.Single(events));
    }

    [Fact]
    public async Task A_Refused_Tool_Is_Refused_And_The_Model_Is_Told()
    {
        _tools.Answer = (_, _) => new ToolExecutionResult(false, "denied by policy", true);
        var model = new ScriptedProvider(new Reply().Calls("Read", "{}"), new Reply().Says("I may not read that."));

        var events = await Send(Runtime(new FixedEngine(new MicrosoftAgentEngine()), model));

        Assert.Contains(events, e => e is RuntimeEvent.PermissionDenied { ToolName: "Read" });
        var result = Assert.IsType<InputContentBlock.ToolResultBlock>(Assert.Single(model.Requests[1].Messages[^1].Content));
        Assert.True(result.IsError);
    }

    [Fact]
    public async Task A_Tool_The_Engine_Does_Not_Know_Is_Answered_By_Sovrant_And_The_Results_Stay_In_Order()
    {
        _tools.Answer = (name, _) => name == "Read" ? new(true, "read") : new(false, $"Unknown tool '{name}'", true);
        var model = new ScriptedProvider(new Reply().Calls("Invented", "{}", "a").Calls("Read", "{}", "b").Calls("Other", "{}", "c"), new Reply().Says("done"));

        await Send(Runtime(new FixedEngine(new MicrosoftAgentEngine()), model));

        Assert.Equal(["Invented", "Read", "Other"], _tools.Ran);
        Assert.Equal(["a", "b", "c"], model.Requests[1].Messages[^1].Content
            .Cast<InputContentBlock.ToolResultBlock>().Select(b => b.ToolUseId));
    }

    [Fact]
    public async Task Tools_Know_Which_Chat_They_Work_For()
    {
        string? seen = null;
        _tools.Answer = (_, _) => { seen = TurnContext.Current?.SessionId; return new(true, "ok"); };
        var runtime = Runtime(new FixedEngine(new MicrosoftAgentEngine()), new Reply().Calls("Read", "{}"), new Reply().Says("done"));

        await Send(runtime);

        Assert.Equal(runtime.SessionId, seen);
    }

    [Fact]
    public async Task A_Failing_Engine_Ends_The_Turn_With_An_Error()
    {
        var events = await Send(Runtime(new FixedEngine(new BrokenEngine()), new Reply().Says("hello")));

        Assert.Equal("Broken failed: it broke", events.OfType<RuntimeEvent.RuntimeError>().Single().Message);
    }

    [Fact]
    public async Task Nothing_Goes_On_After_The_Caller_Stops_Reading()
    {
        var left = new CancellationTokenSource();
        var runtime = Runtime(new FixedEngine(new MicrosoftAgentEngine()),
            new Reply().Says("one").Waits(Task.Delay(Timeout.Infinite, left.Token)).Calls("Read", "{}"), new Reply().Says("two"));

        await foreach (var ev in runtime.RunTurnAsync("please read the files"))
        {
            if (ev is not RuntimeEvent.TextChunk) continue;
            left.CancelAfter(50); // the model goes on a little after the caller has left
            break;
        }

        Assert.Empty(_tools.Ran);
        Assert.Contains(await Send(runtime), e => e is RuntimeEvent.TextChunk { Text: "two" });
    }

    [Fact]
    public async Task Work_That_Is_Not_A_Chat_Stays_On_Sovrants_Own_Engine()
    {
        var runtime = Runtime(new FixedEngine(null), new Reply().Says("hello"));
        runtime.UseOwnEngine();

        Assert.Null((await Send(runtime)).OfType<RuntimeEvent.ModelSelected>().Single().Engine);
    }

    [Fact]
    public async Task The_Setting_Is_For_New_Chats_And_A_Chat_Keeps_Its_Engine()
    {
        var dir = Directory.CreateTempSubdirectory("sovrant-engine");
        try
        {
            await using var db = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, Path.Combine(dir.FullName, "test.db"));
            await db.InitializeAsync();
            var sessions = new SqliteSessionStore(db);
            var settings = new SqliteWorkspaceSettingsStore(db);
            var engines = new AgentEngineSelector([new MicrosoftAgentEngine()], sessions, settings);

            Assert.Equal(AgentEngines.Sovrant, await engines.SelectAsync("a", isNew: true));
            await settings.SetAsync("", WorkspaceSettingsKeys.AgentEngine, AgentEngines.Microsoft);
            Assert.Equal(AgentEngines.Microsoft, await engines.SelectAsync("b", isNew: true));
            Assert.Equal(AgentEngines.Sovrant, await engines.SelectAsync("a", isNew: false));

            await sessions.SetTitleAsync("b", "chat", ownerUserId: "me");
            await engines.KeepAsync("b", AgentEngines.Sovrant, "someone else");
            Assert.Null(await sessions.GetEngineAsync("b"));
            await engines.KeepAsync("b", AgentEngines.Microsoft, "me");
            await settings.SetAsync("", WorkspaceSettingsKeys.AgentEngine, AgentEngines.Sovrant);
            Assert.Equal(AgentEngines.Microsoft, await engines.SelectAsync("b", isNew: false));
        }
        finally
        {
            try { dir.Delete(recursive: true); } catch (IOException) { }
        }
    }

    private ConversationRuntime Runtime(IAgentEngineSelector engines, params Reply[] replies) => Runtime(engines, new ScriptedProvider(replies));

    private ConversationRuntime Runtime(IAgentEngineSelector engines, ScriptedProvider model)
    {
        var registry = new InMemoryToolRegistry();
        registry.Register(new ToolDefinition("Read", JsonDocument.Parse("{}").RootElement), (_, _) => Task.FromResult("unused"));
        return new ConversationRuntime(model, _tools, registry, _store, new SovrantConfig { Model = "test-model" },
            NullLogger<ConversationRuntime>.Instance, engines: engines);
    }

    private static async Task<List<RuntimeEvent>> Send(ConversationRuntime runtime)
    {
        var events = new List<RuntimeEvent>();
        await foreach (var ev in runtime.RunTurnAsync("please read the files"))
            events.Add(ev);
        return events;
    }

    private sealed class Executor : IToolExecutor
    {
        public Func<string, JsonElement, ToolExecutionResult> Answer { get; set; } = (_, _) => new(true, "ok");
        public List<string> Ran { get; } = [];

        public Task<ToolExecutionResult> ExecuteAsync(string toolName, JsonElement input, CancellationToken ct = default)
        {
            Ran.Add(toolName);
            return Task.FromResult(Answer(toolName, input));
        }
    }

    private sealed class FlakyEngine : IAgentEngine
    {
        public bool Works { get; set; }
        public string Id => "flaky";
        public string Name => "Flaky";
        public void EnsureAvailable() { if (!Works) throw new FileNotFoundException("a file is missing"); }
        public Task RunAsync(IAgentEngineTurn turn, CancellationToken ct = default) => new MicrosoftAgentEngine().RunAsync(turn, ct);
    }

    private sealed class BrokenEngine : IAgentEngine
    {
        public string Id => "broken";
        public string Name => "Broken";
        public void EnsureAvailable() { }
        public Task RunAsync(IAgentEngineTurn turn, CancellationToken ct = default) => throw new InvalidOperationException("it broke");
    }
}
