using Sovrant.Runtime.Session;

namespace Sovrant.Runtime.Tests.Session;

public sealed class SessionTokenTotalsTests : IAsyncDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"sovrant_totals_{Guid.NewGuid():N}.db");
    private readonly Sovrant.Runtime.Storage.SqliteStorageProvider _provider;
    private readonly Sovrant.Runtime.Storage.SqliteSessionStore _store;

    public SessionTokenTotalsTests()
    {
        _provider = new Sovrant.Runtime.Storage.SqliteStorageProvider(Microsoft.Extensions.Logging.Abstractions.NullLogger<Sovrant.Runtime.Storage.SqliteStorageProvider>.Instance, _dbPath);
        _provider.InitializeAsync().GetAwaiter().GetResult();
        _store = new Sovrant.Runtime.Storage.SqliteSessionStore(_provider);
    }

    [Fact]
    public async Task SumTokens_AddsEachConversation_AndHonoursTheOwner()
    {
        var entry = new SessionEntry("e1", DateTimeOffset.UtcNow, "assistant", "hi") { InputTokens = 3, OutputTokens = 5 };
        await _store.AppendAsync("mine", entry, "alice");
        await _store.AppendAsync("mine", entry with { Id = "e2" }, "alice");
        await _store.AppendAsync("theirs", entry with { Id = "e3" }, "bob");

        var mine = await _store.SumTokensAsync("alice");
        var all = await _store.SumTokensAsync();

        Assert.Equal(new SessionTokenTotals(6, 10), Assert.Single(mine).Value);
        Assert.Equal(2, all.Count);
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        try { File.Delete(_dbPath); } catch (IOException) { /* still held by the SQLite pool */ }
    }
}
