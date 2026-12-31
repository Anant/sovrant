using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Api.Routing;
using Sovrant.Api.Types;
using Sovrant.Engine.Microsoft;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Conversation.Engines;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Tools;
using static Sovrant.Runtime.Tests.Conversation.AgentLoopTests;

namespace Sovrant.Runtime.Tests.Conversation;

/// <summary>Related tools are sent as a group, when the chat needs them.</summary>
public sealed class ToolGroupTests
{
    private readonly List<string> _ran = [];
    private readonly List<RuntimeEvent> _events = [];
    private readonly GroupStore _store = new();

    private static readonly string[] Registered = ["Read", "DocumentGenerate", "Agent", "crm_find"];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Group_Is_Sent_Once_The_Model_Loads_It(bool microsoft)
    {
        var model = new ScriptedProvider(
            new Reply().Calls("LoadTools", """{"group":"documents"}"""),
            new Reply().Calls("DocumentGenerate", "{}"),
            new Reply().Says("done"));

        await Ask(model, microsoft: microsoft);

        Assert.Equal(["LoadTools", "Read", "crm_find"], Offered(model, 0));
        Assert.Equal(["DocumentGenerate", "LoadTools", "Read", "crm_find"], Offered(model, 1));
        Assert.Equal(["DocumentGenerate"], _ran); // the loader isn't a tool that runs
        Assert.Equal("loaded=documents", _store.ToolGroups);
    }

    [Fact]
    public async Task A_Loaded_Group_Is_Still_Sent_When_The_Chat_Is_Opened_Again()
    {
        _store.ToolGroups = "loaded=documents";
        var model = new ScriptedProvider(new Reply().Says("done"));

        await Ask(model);

        Assert.Equal(["DocumentGenerate", "LoadTools", "Read", "crm_find"], Offered(model, 0));
    }

    [Fact]
    public async Task A_Group_That_Is_On_Is_Sent_From_The_Start()
    {
        var model = new ScriptedProvider(new Reply().Says("done"));

        await Ask(model, choices: new() { ["documents"] = ToolGroupMode.On });

        Assert.Equal(["DocumentGenerate", "LoadTools", "Read", "crm_find"], Offered(model, 0));
        Assert.Equal("documents=on", _store.ToolGroups);
    }

    [Fact]
    public async Task A_Group_That_Is_Off_Is_Neither_Loaded_Nor_Run()
    {
        _store.ToolGroups = "loaded=documents";
        var model = new ScriptedProvider(
            new Reply().Calls("LoadTools", """{"group":"documents"}"""),
            new Reply().Calls("DocumentGenerate", "{}"),
            new Reply().Says("done"));

        await Ask(model, choices: new() { ["documents"] = ToolGroupMode.Off });

        Assert.All(Enumerable.Range(0, 3), i => Assert.DoesNotContain("DocumentGenerate", Offered(model, i)));
        Assert.Empty(_ran);
        Assert.Equal("Documents", _events.OfType<RuntimeEvent.ToolGroupNeeded>().First().GroupName);
        Assert.Equal("documents=off", _store.ToolGroups);
    }

    [Fact]
    public async Task An_Agent_With_Its_Own_List_Has_Its_Tools_From_The_Start()
    {
        var model = new ScriptedProvider(new Reply().Says("done"));

        await Ask(model, agentTools: ["Read", "DocumentGenerate"]);

        Assert.Equal(["DocumentGenerate", "Read", "crm_find"], Offered(model, 0));
    }

    [Fact]
    public void Saved_Choices_Read_Back()
    {
        var state = ToolGroupState.Parse("agents=off;documents=on;loaded=extras;nonsense");

        Assert.Equal(ToolGroupMode.Off, state.ModeOf("agents"));
        Assert.True(state.IsSent("documents"));
        Assert.True(state.IsSent("extras"));
        Assert.Equal("agents=off;documents=on;loaded=extras", state.ToString());
    }

    private static IEnumerable<string> Offered(ScriptedProvider model, int request) =>
        model.Requests[request].Tools!.Select(t => t.Name).Order(StringComparer.Ordinal);

    private async Task Ask(
        ScriptedProvider model, bool microsoft = false,
        Dictionary<string, ToolGroupMode>? choices = null, string[]? agentTools = null)
    {
        var tools = new InMemoryToolRegistry();
        foreach (var name in Registered)
            tools.Register(new ToolDefinition(name, JsonDocument.Parse("{}").RootElement), (_, _) => Task.FromResult("unused"));
        var integrations = new Sovrant.Runtime.Mcp.McpClientRegistry();
        integrations.MapTool("crm_find", "crm");

        var collection = new ServiceCollection()
            .AddSingleton<ISmartRouter>(model)
            .AddSingleton<IToolExecutor>(new Recorder(_ran))
            .AddSingleton<IToolRegistry>(tools)
            .AddSingleton<ISessionStore>(_store)
            .AddSingleton(new SovrantConfig { Model = "test-model" })
            .AddSingleton<ILogger<ConversationRuntime>>(NullLogger<ConversationRuntime>.Instance)
            .AddSingleton(integrations);
        if (microsoft)
            collection.AddSingleton<IAgentEngineSelector>(new FixedEngine(new MicrosoftAgentEngine()));
        var services = collection.BuildServiceProvider();

        var chat = ConversationRuntimeFactory.CreateChat(services, null, allowedTools: agentTools);
        await chat.InitializeSessionAsync("s1", ct: TestContext.Current.CancellationToken);
        var config = new SessionConfig { AllowedMcpServers = ["crm"], ToolGroups = choices };
        using var session = SessionContext.Push(config);

        await foreach (var ev in chat.RunTurnAsync("make a word file from a.txt", TestContext.Current.CancellationToken))
            _events.Add(ev);
    }

    private sealed class GroupStore : ToolCountCapTests.InMemorySessionStore, ISessionStore
    {
        public string? ToolGroups { get; set; }

        public Task SetToolGroupsAsync(string sessionId, string toolGroups, string? ownerUserId = null, CancellationToken ct = default)
        {
            ToolGroups = toolGroups;
            return Task.CompletedTask;
        }

        public Task<string?> GetToolGroupsAsync(string sessionId, CancellationToken ct = default) => Task.FromResult(ToolGroups);
    }

    private sealed class Recorder(List<string> ran) : IToolExecutor
    {
        public Task<ToolExecutionResult> ExecuteAsync(string toolName, JsonElement input, CancellationToken ct = default)
        {
            ran.Add(toolName);
            return Task.FromResult(new ToolExecutionResult(true, "contents"));
        }
    }
}
