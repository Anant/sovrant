using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Storage;

namespace Sovrant.Runtime.Tests.Storage;

/// <summary>
/// Verifies the master AES key lives in a locked-down file outside the DB, and that a
/// V039-era key still in the <c>keystore</c> table is migrated to that file on first use.
/// </summary>
public sealed class SqliteCredentialStoreKeyFileTests : IAsyncDisposable
{
    private readonly string _dbPath;
    private readonly string _keyFilePath;
    private readonly SqliteStorageProvider _provider;

    public SqliteCredentialStoreKeyFileTests()
    {
        var id = Guid.NewGuid().ToString("N");
        _dbPath = Path.Combine(Path.GetTempPath(), $"sovrant_cred_{id}.db");
        _keyFilePath = Path.Combine(Path.GetTempPath(), $"sovrant_cred_{id}.keystore");
        _provider = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, _dbPath);
        _provider.InitializeAsync().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        TryDelete(_dbPath);
        TryDelete(_keyFilePath);
    }

    private static void TryDelete(string path)
    {
        if (File.Exists(path))
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private int KeystoreRowCount()
    {
        using var conn = ((ISqliteConnectionFactory)_provider).CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM keystore";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    [Fact]
    public async Task FirstRun_WritesKeyToFile_NotToDatabase()
    {
        using var store = new SqliteCredentialStore(_provider, _keyFilePath);

        await store.StoreAsync("api-key", "s3cr3t");

        Assert.True(File.Exists(_keyFilePath), "master key should be written to the key file");
        Assert.Equal(0, KeystoreRowCount());
        Assert.Equal("s3cr3t", await store.RetrieveAsync("api-key"));

        if (!OperatingSystem.IsWindows())
        {
            var mode = File.GetUnixFileMode(_keyFilePath);
            Assert.Equal(UnixFileMode.None, mode & (UnixFileMode.GroupRead | UnixFileMode.OtherRead));
        }
    }

    [Fact]
    public async Task StoresStartingAtOnce_AllUseTheSameKey()
    {
        // A race shows only now and then, so there are several first starts.
        for (var round = 0; round < 25; round++)
        {
            File.Delete(_keyFilePath);
            var stores = Enumerable.Range(0, 8).Select(_ => new SqliteCredentialStore(_provider, _keyFilePath)).ToList();
            try
            {
                await Task.WhenAll(stores.Select((store, i) => Task.Run(() => store.StoreAsync($"key-{i}", $"value-{i}"))));

                using var reader = new SqliteCredentialStore(_provider, _keyFilePath);
                for (var i = 0; i < stores.Count; i++)
                    Assert.Equal($"value-{i}", await reader.RetrieveAsync($"key-{i}"));
            }
            finally
            {
                stores.ForEach(store => store.Dispose());
            }
        }
    }

    [Fact]
    public async Task V039Key_InDatabase_IsMigratedToFileAndRemovedFromDb()
    {
        // Simulate a V039-era install: master key sitting in the keystore table, no key file.
        var keyHex = Convert.ToHexString(new byte[32]); // deterministic all-zero key is fine for the test
        using (var conn = ((ISqliteConnectionFactory)_provider).CreateConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "INSERT OR REPLACE INTO keystore (scope, key_hex) VALUES ('default', $hex)";
            cmd.Parameters.AddWithValue("$hex", keyHex);
            await cmd.ExecuteNonQueryAsync();
        }

        // Pre-seed a credential encrypted under that key via a first store instance, then
        // confirm a fresh instance reading only the file can still decrypt it.
        using (var seeding = new SqliteCredentialStore(_provider, _keyFilePath))
            await seeding.StoreAsync("api-key", "migrated-secret");

        // Migration should have moved the key to the file and cleared the DB row.
        Assert.True(File.Exists(_keyFilePath));
        Assert.Equal(0, KeystoreRowCount());

        // A new instance (no in-memory key cached) must read the file and decrypt.
        using var reopened = new SqliteCredentialStore(_provider, _keyFilePath);
        Assert.Equal("migrated-secret", await reopened.RetrieveAsync("api-key"));
    }
}
