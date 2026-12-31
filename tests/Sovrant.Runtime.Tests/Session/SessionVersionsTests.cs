using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Tools;
using static Sovrant.Runtime.Tests.Conversation.AgentLoopTests;

namespace Sovrant.Runtime.Tests.Session;

/// <summary>Message versions (Phase 152): nothing is overwritten, and only the version on screen is read.</summary>
public sealed class SessionVersionsTests : IAsyncDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"sovrant_versions_{Guid.NewGuid():N}.db");
    private readonly SqliteStorageProvider _provider;
    private readonly ISessionStore _store;

    public SessionVersionsTests()
    {
        _provider = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, _dbPath);
        _provider.InitializeAsync().GetAwaiter().GetResult();
        _store = new SqliteSessionStore((ISqliteConnectionFactory)_provider);
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        try { File.Delete(_dbPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp file still held */ }
    }

    private Task Add(string id, string role, string content) =>
        _store.AppendAsync("s", new SessionEntry(id, DateTimeOffset.UtcNow, role, content), "me");

    private async Task<string> OnScreen() => string.Join(' ', (await _store.LoadAsync("s", "me")).Select(e => e.Id));

    private async Task TwoTurns()
    {
        await Add("u1", "user", "hello");
        await Add("a1", "assistant", "hi");
        await Add("u2", "user", "short");
        await Add("a2", "assistant", "ok");
    }

    [Fact]
    public async Task A_Chat_Without_Versions_Has_None()
    {
        await TwoTurns();

        Assert.Empty((await _store.GetVersionsAsync("s", "me")).Messages);
        Assert.Equal("u1 a1 u2 a2", await OnScreen());
    }

    [Fact]
    public async Task A_New_Version_Keeps_The_Earlier_One_And_Both_Can_Be_Shown()
    {
        await TwoTurns();

        Assert.True(await _store.StartVersionAsync("s", "u2", "me"));
        await Add("u2b", "user", "shorter");
        await Add("a2b", "assistant", "k");

        Assert.Equal("u1 a1 u2b a2b", await OnScreen());
        var version = Assert.Single((await _store.GetVersionsAsync("s", "me")).Messages);
        Assert.Equal(new MessageVersion("u2b", 2, 2, "u2", null, false), version);

        Assert.True(await _store.ShowVersionAsync("s", "u2", "me"));
        Assert.Equal("u1 a1 u2 a2", await OnScreen());

        // The conversation goes on from the version on screen.
        await Add("u3", "user", "more");
        Assert.Equal("u1 a1 u2 a2 u3", await OnScreen());
        Assert.True(await _store.ShowVersionAsync("s", "u2b", "me"));
        Assert.Equal("u1 a1 u2b a2b", await OnScreen());
    }

    [Fact]
    public async Task The_Same_Text_Again_Is_A_Second_Reply_And_The_First_Message_Can_Have_Versions()
    {
        await TwoTurns();

        Assert.True(await _store.StartVersionAsync("s", "u1", "me"));
        await Add("u1b", "user", "hello");
        await Add("a1b", "assistant", "hey");

        Assert.Equal("u1b a1b", await OnScreen());
        Assert.True(Assert.Single((await _store.GetVersionsAsync("s", "me")).Messages).SameText);
    }

    [Fact]
    public async Task A_Version_Started_And_Never_Written_Can_Be_Undone()
    {
        await TwoTurns();
        Assert.True(await _store.StartVersionAsync("s", "u2", "me"));

        var state = await _store.GetVersionsAsync("s", "me");
        Assert.NotNull(state.UnfinishedEntryId);
        Assert.True(await _store.ShowVersionAsync("s", state.UnfinishedEntryId, "me"));
        Assert.Equal("u1 a1 u2 a2", await OnScreen());
        Assert.Null((await _store.GetVersionsAsync("s", "me")).UnfinishedEntryId);
    }

    [Fact]
    public async Task Only_The_Owner_Can_Make_Or_Show_A_Version()
    {
        await TwoTurns();

        Assert.False(await _store.StartVersionAsync("s", "u2", "someone-else"));
        Assert.False(await _store.ShowVersionAsync("s", "u2", "someone-else"));
        Assert.Empty((await _store.GetVersionsAsync("s", "someone-else")).Messages);
        Assert.Equal("u1 a1 u2 a2", await OnScreen());
    }

    [Fact]
    public async Task A_Summary_Made_In_One_Version_Is_Not_Used_In_Another()
    {
        await TwoTurns();
        await Add("u3", "user", "third");
        await Add("c", ConversationCompaction.EntryRole, "summary");
        await Add("a3", "assistant", "done");

        Assert.True(await _store.StartVersionAsync("s", "u3", "me"));
        await Add("u3b", "user", "third, again");

        Assert.Equal("u1 a1 u2 a2 u3b", await OnScreen());
        Assert.Equal(2, Assert.Single((await _store.GetVersionsAsync("s", "me")).Messages).Count);
    }

    [Fact]
    public async Task The_Model_Is_Sent_Only_The_Version_On_Screen_After_A_Reload()
    {
        var model = new ScriptedProvider(new Reply().Says("first"), new Reply().Says("second"), new Reply().Says("third"));
        var runtime = new ConversationRuntime(model, null!, new InMemoryToolRegistry(), _store, new SovrantConfig { Model = "test-model" },
            NullLogger<ConversationRuntime>.Instance);
        await runtime.InitializeSessionAsync("s", "me");
        await Send(runtime, "one");
        await Send(runtime, "two");

        var two = (await _store.LoadAsync("s", "me")).Single(e => e.Content == "two");
        Assert.True(await _store.StartVersionAsync("s", two.Id, "me"));
        await runtime.ReloadHistoryAsync();
        await Send(runtime, "two, edited");

        var sent = JsonSerializer.Serialize(model.Requests[^1].Messages);
        Assert.Contains("first", sent, StringComparison.Ordinal);
        Assert.Contains("two, edited", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("second", sent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)] // Desktop pools its runtimes without an owner
    [InlineData("me")]
    public async Task The_Pooled_Conversation_Reads_The_Version_On_Screen(string? pooledFor)
    {
        var model = new ScriptedProvider(new Reply().Says("first"), new Reply().Says("second"), new Reply().Says("third"));
        var services = new ServiceCollection().AddSingleton(_store);
        services.AddTransient<IConversationRuntime>(_ => new ConversationRuntime(model, null!, new InMemoryToolRegistry(), _store,
            new SovrantConfig { Model = "test-model" }, NullLogger<ConversationRuntime>.Instance));
        var pool = new RuntimeSessionPool(services.BuildServiceProvider());
        var runtime = (await pool.GetOrCreateAsync("s", ownerUserId: pooledFor)).Runtime;
        var owner = pooledFor ?? Environment.GetEnvironmentVariable("SOVRANT_USER_ID") ?? Environment.UserName;
        await Send(runtime, "one");
        await Send(runtime, "two");

        var two = (await _store.LoadAsync("s")).Single(e => e.Content == "two");
        Assert.True(await VersionActions.StartAsync(_store, pool, "s", two.Id, owner));
        await Send(runtime, "two, again");

        Assert.DoesNotContain("second", JsonSerializer.Serialize(model.Requests[^1].Messages), StringComparison.Ordinal);
    }

    private static async Task Send(IConversationRuntime runtime, string message)
    {
        await foreach (var _ in runtime.RunTurnAsync(message)) { }
    }
}
