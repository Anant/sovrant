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
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Tools;
using static Sovrant.Runtime.Tests.Conversation.AgentLoopTests;

namespace Sovrant.Runtime.Tests.Conversation;

/// <summary>A chat with an agent has the tools on that agent's list, on either engine.</summary>
public sealed class AgentChatToolsTests
{
    private readonly List<string> _ran = [];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_The_Agents_Tools_Are_Offered_And_Run(bool microsoft)
    {
        var model = new ScriptedProvider(
            new Reply().Calls("Write", """{"file":"a.txt"}"""), new Reply().Calls("Read", """{"file":"a.txt"}"""), new Reply().Says("done"));

        var results = await Ask(model, microsoft, "reviewer");

        Assert.Equal(["Read", "crm_find"], Offered(model));
        Assert.Contains("not available to this agent", results[0], StringComparison.Ordinal);
        Assert.Equal(["Read"], _ran);
        Assert.Contains("You review code.", JsonSerializer.Serialize(model.Requests[0]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("coder")] // lists no tools, which means all
    [InlineData("gone")] // no longer exists
    [InlineData(null)]
    public async Task Without_A_List_Every_Tool_Is_Offered(string? agent)
    {
        var model = new ScriptedProvider(new Reply().Says("done"));

        await Ask(model, microsoft: false, agent);

        Assert.Equal(["Read", "Write", "crm_find"], Offered(model));
    }

    /// <summary>A server isn't told the agent with each message: it goes by the one saved with the conversation.</summary>
    [Fact]
    public async Task The_Saved_Agent_Applies_When_None_Is_Named()
    {
        var model = new ScriptedProvider(new Reply().Says("done"));

        await Ask(model, microsoft: false, agent: null, saved: "reviewer");

        Assert.Equal(["Read", "crm_find"], Offered(model));
        Assert.Contains("You review code.", JsonSerializer.Serialize(model.Requests[0]), StringComparison.Ordinal);
    }

    private static IEnumerable<string> Offered(ScriptedProvider model) =>
        model.Requests[0].Tools!.Select(t => t.Name).Order(StringComparer.Ordinal);

    private async Task<List<string>> Ask(ScriptedProvider model, bool microsoft, string? agent, string? saved = null)
    {
        var tools = new InMemoryToolRegistry();
        foreach (var name in new[] { "Read", "Write", "crm_find" })
            tools.Register(new ToolDefinition(name, JsonDocument.Parse("{}").RootElement), (_, _) => Task.FromResult("unused"));
        var integrations = new McpClientRegistry();
        integrations.MapTool("crm_find", "crm");

        var sessions = new ToolCountCapTests.InMemorySessionStore();
        if (saved is not null) await sessions.SetAgentNameAsync("s1", saved);
        var services = new ServiceCollection()
            .AddSingleton<ISmartRouter>(model)
            .AddSingleton<IToolExecutor>(new Recorder(_ran))
            .AddSingleton<IToolRegistry>(tools)
            .AddSingleton<ISessionStore>(sessions)
            .AddSingleton(new SovrantConfig { Model = "test-model" })
            .AddSingleton<ILogger<ConversationRuntime>>(NullLogger<ConversationRuntime>.Instance)
            .AddSingleton(integrations)
            .AddSingleton<IAgentProfiles>(new Profiles())
            .AddTransient<IConversationRuntime>(sp => ConversationRuntimeFactory.CreateChat(sp, null));
        if (microsoft)
            services.AddSingleton<IAgentEngineSelector>(new FixedEngine(new MicrosoftAgentEngine()));

        var pool = new RuntimeSessionPool(services.BuildServiceProvider());
        var chat = await pool.GetOrCreateAsync("s1", agentName: agent, ct: TestContext.Current.CancellationToken);
        chat.Config.AllowedMcpServers = ["crm"];
        using var session = SessionContext.Push(chat.Config);

        var results = new List<string>();
        await foreach (var ev in chat.Runtime.RunTurnAsync("read the file a.txt", TestContext.Current.CancellationToken))
            if (ev is RuntimeEvent.ToolResult result) results.Add(result.Content);
        return results;
    }

    private sealed class Profiles : IAgentProfiles
    {
        public AgentProfile? Find(string name) => name switch
        {
            "reviewer" => new("You review code.", ["read"]), // typed by hand, so the case may differ
            "coder" => new("You write code.", []),
            _ => null,
        };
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
