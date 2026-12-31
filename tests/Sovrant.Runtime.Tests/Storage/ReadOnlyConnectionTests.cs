using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Storage;

namespace Sovrant.Runtime.Tests.Storage;

/// <summary>
/// A read-only connection must never decide what a read-write one may do, whichever opens first.
/// </summary>
public sealed class ReadOnlyConnectionTests : IAsyncDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"sovrant_readonly_{Guid.NewGuid():N}.db");
    private readonly SqliteStorageProvider _provider;

    public ReadOnlyConnectionTests()
    {
        _provider = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, _dbPath);
        _provider.InitializeAsync().GetAwaiter().GetResult();
        using var connection = _provider.CreateConnection();
        // Leaves the file with no open connection, as when the pool drops idle ones.
        SqliteConnection.ClearPool(connection);
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        try { File.Delete(_dbPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp file still held */ }
    }

    [Fact]
    public void Writes_Work_While_A_Read_Only_Connection_Opened_First()
    {
        using var reader = _provider.CreateReadOnlyConnection();

        Write();
    }

    [Fact]
    public void Writes_Work_After_A_Health_Check_On_An_Idle_Database()
    {
        Assert.True(_provider.CheckHealth().Ok);

        Write();
    }

    [Fact]
    public void A_Read_Only_Connection_Still_Refuses_Writes()
    {
        using var reader = _provider.CreateReadOnlyConnection();
        using var cmd = reader.CreateCommand();
        cmd.CommandText = "CREATE TABLE readonly_probe (id INTEGER)";

        Assert.Equal(8, Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery()).SqliteErrorCode);
    }

    private void Write()
    {
        using var writer = _provider.CreateConnection();
        using var cmd = writer.CreateCommand();
        cmd.CommandText = "CREATE TABLE readonly_probe (id INTEGER)";
        cmd.ExecuteNonQuery();
    }
}
