using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.ChatFiles;
using Sovrant.Runtime.Library;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Tools;
using Sovrant.Runtime.Tests.Conversation;

namespace Sovrant.Runtime.Tests.ChatFiles;

/// <summary>Phase 146 step 2 — files attached to chats.</summary>
public sealed class ChatFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sovrant-chat-files-" + Guid.NewGuid().ToString("N"));
    private readonly LocalChatFileStore _store;

    public ChatFileTests() => _store = new LocalChatFileStore(_root, maxFileBytes: 100);

    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private Task<ChatFile> AddAsync(string chat, string name, string content = "a,b", string? user = "ana") =>
        _store.AddAsync(chat, name, new MemoryStream(Encoding.UTF8.GetBytes(content)), user, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData(@"C:\temp\report.csv", "report.csv")]
    [InlineData("..", "file")]
    [InlineData("a:b?.txt", "a_b_.txt")]
    public async Task AName_NeverNamesAFolder(string given, string kept)
    {
        var file = await AddAsync("chat-1", given);

        Assert.Equal(kept, file.Name);
        Assert.StartsWith(_root, _store.PathOf("chat-1", file), StringComparison.Ordinal);
        Assert.True(File.Exists(_store.PathOf("chat-1", file)));
    }

    [Fact]
    public async Task AFileThatIsTooLarge_IsNotKept()
    {
        await Assert.ThrowsAsync<ChatFileException>(() => AddAsync("chat-1", "big.txt", new string('x', 101)));

        Assert.Empty(await _store.ListAsync("chat-1", TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task OnlyTenFilesCanWait_AndSentOnesDoNotCount()
    {
        var first = await AddAsync("chat-1", "0.txt");
        for (var i = 1; i < ChatFileLimits.PerMessage; i++)
            await AddAsync("chat-1", $"{i}.txt");

        await Assert.ThrowsAsync<ChatFileException>(() => AddAsync("chat-1", "11.txt"));

        await _store.MarkSentAsync("chat-1", [first.Id], "m1", TestContext.Current.CancellationToken);
        await AddAsync("chat-1", "11.txt");
    }

    [Fact]
    public async Task ASentFile_StaysUntilItsChatGoes()
    {
        var file = await AddAsync("chat-1", "a.txt");
        await _store.MarkSentAsync("chat-1::provider", [file.Id, "unknown"], "m1", TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<ChatFileException>(() => _store.RemoveAsync("chat-1", file.Id, TestContext.Current.CancellationToken));
        Assert.Equal(["m1"], Assert.Single(await _store.ListAsync("chat-1", TestContext.Current.CancellationToken)).MessageIds);

        _store.DeleteChat("chat-1");
        Assert.Empty(await _store.ListAsync("chat-1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AChatWithoutAnOwner_ShowsOnlyYourOwnFiles()
    {
        await AddAsync("chat-1", "mine.txt", user: "ana");
        await AddAsync("chat-1", "theirs.txt", user: "bo");
        var files = await _store.ListAsync("chat-1", TestContext.Current.CancellationToken);

        Assert.Equal("mine.txt", Assert.Single(ChatFileVisibility.For(files, chatOwner: null, "ana")).Name);
        Assert.Equal(2, ChatFileVisibility.For(files, chatOwner: "ana", "ana").Count);
        Assert.Empty(ChatFileVisibility.For(files, chatOwner: "bo", "ana"));
    }

    [Fact]
    public async Task ASentFile_IsListedForTheModel_WithATool_ToReadIt()
    {
        var file = await AddAsync("chat-files-turn", "prices.csv");
        var router = new ToolCountCapTests.FakeRouter();
        var runtime = new ConversationRuntime(
            router: router,
            toolExecutor: new ToolCountCapTests.StubToolExecutor(),
            // No file tools at all, as on a shared server.
            toolRegistry: new InMemoryToolRegistry(),
            sessionStore: new ToolCountCapTests.InMemorySessionStore(),
            config: new SovrantConfig { Model = "test-model" },
            logger: NullLogger<ConversationRuntime>.Instance,
            chatFiles: _store);
        await runtime.InitializeSessionAsync("chat-files-turn", ct: TestContext.Current.CancellationToken);

        using (TurnFiles.Begin([file.Id]))
        {
            await foreach (var _ in runtime.RunTurnAsync("hi", TestContext.Current.CancellationToken)) { }
        }

        Assert.Contains("1. prices.csv", router.Provider.LastSystem, StringComparison.Ordinal);
        Assert.DoesNotContain(_root, router.Provider.LastSystem, StringComparison.Ordinal);
        Assert.Equal(AttachedFiles.ToolName, Assert.Single(router.Provider.LastTools!).Name);
        Assert.True(Assert.Single(await _store.ListAsync("chat-files-turn", TestContext.Current.CancellationToken)).Sent);
    }

    [Fact]
    public async Task ADocument_IsReadThroughItsTextReader()
    {
        var file = await _store.AddAsync("chat-1", "plan.docx", new MemoryStream([1, 2, 3]), "ana", TestContext.Current.CancellationToken);
        var attached = new AttachedFile(1, file, _store.PathOf("chat-1", file));
        Task<string> Read() => AttachedFiles.ReadAsync(JsonElement.Parse("""{"file":1}"""), TestContext.Current.CancellationToken);

        using (AttachedFiles.Begin([attached], [new FakeDocumentReader()]))
            Assert.Contains("the plan", await Read(), StringComparison.Ordinal);
        using (AttachedFiles.Begin([attached], []))
            Assert.StartsWith("Error:", await Read(), StringComparison.Ordinal);
    }

    private sealed class FakeDocumentReader : ILibraryTextExtractor
    {
        public IReadOnlyCollection<string> Extensions { get; } = [".docx"];

        public ExtractedText Extract(string fileName, byte[] content) => new([new LibrarySection("page 1", "the plan")], 1);
    }

    [Fact]
    public async Task TheReadingTool_ReadsOnlyTheChatsFiles()
    {
        var file = await AddAsync("chat-1", "a.csv", "one\ntwo\nthree");
        var attached = new AttachedFile(1, file, _store.PathOf("chat-1", file));
        Task<string> Read(string input) => AttachedFiles.ReadAsync(JsonElement.Parse(input), TestContext.Current.CancellationToken);

        using (AttachedFiles.Begin([attached], []))
        {
            Assert.Contains("two", await Read("""{"file":1,"offset":2,"limit":1}"""), StringComparison.Ordinal);
            Assert.DoesNotContain("three", await Read("""{"file":"1","offset":2,"limit":1}"""), StringComparison.Ordinal);
            Assert.StartsWith("Error", await Read("""{"file":2}"""), StringComparison.Ordinal);
            Assert.StartsWith("Error", await Read("""{"file":"/etc/passwd"}"""), StringComparison.Ordinal);
        }

        Assert.StartsWith("Error", await Read("""{"file":1}"""), StringComparison.Ordinal);
    }
}
