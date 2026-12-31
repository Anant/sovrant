using System.Security.Cryptography;
using System.Text;
using Sovrant.Runtime.Mcp;

namespace Sovrant.Runtime.Storage;

/// <summary>
/// SQLite-backed credential store. Encrypts blobs with AES-256-GCM (same as
/// <see cref="AesGcmCredentialStore"/>) and stores the ciphertext in the <c>credentials</c>
/// table, but keeps the AES master key in a locked-down file <em>outside</em> the database
/// (<c>~/.sovrant/credentials/.keystore</c>, user-only permissions on POSIX). Keeping the key
/// beside the ciphertext in the same DB file would mean a single leaked database gives up both
/// the lock and the key, so the key lives on its own.
/// </summary>
/// <remarks>
/// Migration is automatic and happens once, on first key access:
/// <list type="bullet">
///   <item>If the key file already exists, it is used as-is.</item>
///   <item>If a V039-era install has the key in the <c>keystore</c> DB table, the key is written
///         to the file and, only once that write succeeds, removed from the DB.</item>
///   <item>Otherwise a fresh key is generated and written to the file.</item>
/// </list>
/// </remarks>
internal sealed class SqliteCredentialStore : ICredentialStore, IDisposable
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const string KeyScope = "default";

    private readonly ISqliteConnectionFactory _connectionFactory;
    private readonly string _keyFilePath;
    private byte[]? _masterKey;
    private readonly SemaphoreSlim _keyInit = new(1, 1);

    public SqliteCredentialStore(ISqliteConnectionFactory connectionFactory, string? keyFilePath = null)
    {
        _connectionFactory = connectionFactory;
        _keyFilePath = keyFilePath ?? DefaultKeyFilePath();
    }

    private static string DefaultKeyFilePath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".sovrant", "credentials", ".keystore");

    public async Task StoreAsync(string key, string value, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);

        var masterKey = await GetOrCreateMasterKeyAsync(ct).ConfigureAwait(false);
        var plaintext = Encoding.UTF8.GetBytes(value);

        var nonce = new byte[NonceSize];
        RandomNumberGenerator.Fill(nonce);

        var tag = new byte[TagSize];
        var ciphertext = new byte[plaintext.Length];

        using var aes = new AesGcm(masterKey, TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);

        var keyHash = ComputeKeyHash(key);

        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO credentials (key_hash, user_id, nonce, tag, ciphertext, updated_at)
            VALUES ($hash, $uid, $nonce, $tag, $ct, strftime('%Y-%m-%dT%H:%M:%fZ', 'now'))
            """;
        cmd.Parameters.AddWithValue("$hash", keyHash);
        cmd.Parameters.AddWithValue("$uid", Environment.GetEnvironmentVariable("SOVRANT_USER_ID") ?? Environment.UserName);
        cmd.Parameters.AddWithValue("$nonce", nonce);
        cmd.Parameters.AddWithValue("$tag", tag);
        cmd.Parameters.AddWithValue("$ct", ciphertext);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<string?> RetrieveAsync(string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        var keyHash = ComputeKeyHash(key);

        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT nonce, tag, ciphertext FROM credentials WHERE key_hash = $hash";
        cmd.Parameters.AddWithValue("$hash", keyHash);

        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;

        var masterKey = await GetOrCreateMasterKeyAsync(ct).ConfigureAwait(false);

        var nonce = (byte[])reader["nonce"];
        var tag = (byte[])reader["tag"];
        var ciphertext = (byte[])reader["ciphertext"];
        var plaintext = new byte[ciphertext.Length];

        try
        {
            using var aes = new AesGcm(masterKey, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }

        return Encoding.UTF8.GetString(plaintext);
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        var keyHash = ComputeKeyHash(key);

        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM credentials WHERE key_hash = $hash";
        cmd.Parameters.AddWithValue("$hash", keyHash);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public void Dispose() => _keyInit.Dispose();

    // ── Master key ────────────────────────────────────────────────────────────

    private async Task<byte[]> GetOrCreateMasterKeyAsync(CancellationToken ct)
    {
        if (_masterKey is not null)
            return _masterKey;

        await _keyInit.WaitAsync(ct).ConfigureAwait(false);
        try
        {
#pragma warning disable CA1508 // double-check pattern
            _masterKey ??= await LoadOrCreateKeyAsync(ct).ConfigureAwait(false);
#pragma warning restore CA1508
            return _masterKey;
        }
        finally
        {
            _keyInit.Release();
        }
    }

    private async Task<byte[]> LoadOrCreateKeyAsync(CancellationToken ct)
    {
        // 1 — Authoritative source: the locked-down key file outside the DB.
        var fromFile = await ReadKeyFromFileAsync(ct).ConfigureAwait(false);
        if (fromFile is not null)
            return fromFile;

        // 2 — Migrate a V039-era key out of the DB keystore table into the file.
        //     Only remove the DB copy once the file write succeeds, so the key is
        //     never lost if the credentials directory happens to be read-only.
        var fromDb = await ReadKeyFromDbAsync(ct).ConfigureAwait(false);
        if (fromDb is not null)
        {
            var kept = await TryCreateKeyFileAsync(fromDb, ct).ConfigureAwait(false);
            if (kept is not null && kept.AsSpan().SequenceEqual(fromDb))
                await DeleteKeyFromDbAsync(ct).ConfigureAwait(false);
            return fromDb;
        }

        // 3 — First run: generate a new key and persist it to the file.
        var key = new byte[KeySize];
        RandomNumberGenerator.Fill(key);
        return await TryCreateKeyFileAsync(key, ct).ConfigureAwait(false)
            ?? throw new IOException($"Unable to write the credential key file at '{_keyFilePath}'.");
    }

    private async Task<byte[]?> ReadKeyFromFileAsync(CancellationToken ct)
    {
        if (!File.Exists(_keyFilePath))
            return null;

        try
        {
            var hex = (await File.ReadAllTextAsync(_keyFilePath, ct).ConfigureAwait(false)).Trim();
            return hex.Length == KeySize * 2 ? Convert.FromHexString(hex) : null;
        }
        catch (IOException)
        {
            return null; // another copy of Sovrant is writing it
        }
    }

    // Creates the key file, or takes the key already in it: two copies of Sovrant starting for the first time
    // would otherwise each encrypt with a key the other overwrites. Creating with CreateNew is the one step only
    // one of them can win (File.Move without overwrite is not, on Linux). Returns the key the file now holds, or
    // null when it can't be written.
    private async Task<byte[]?> TryCreateKeyFileAsync(byte[] key, CancellationToken ct)
    {
        try
        {
            var dir = Path.GetDirectoryName(_keyFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            try
            {
                await WriteKeyFileAsync(FileMode.CreateNew, key, ct).ConfigureAwait(false);
                return key;
            }
            catch (IOException) when (File.Exists(_keyFilePath))
            {
                // Someone else made it and may still be writing it.
                for (var attempt = 0; attempt < 20; attempt++)
                {
                    if (await ReadKeyFromFileAsync(ct).ConfigureAwait(false) is { } existing)
                        return existing;
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }

                await WriteKeyFileAsync(FileMode.Create, key, ct).ConfigureAwait(false); // what is there is not a key
                return key;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task WriteKeyFileAsync(FileMode mode, byte[] key, CancellationToken ct)
    {
        // Restrict to the owner on POSIX; Windows relies on profile-directory ACLs.
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var writer = new StreamWriter(_keyFilePath, Encoding.ASCII, options);
        await using (writer.ConfigureAwait(false))
            await writer.WriteAsync(Convert.ToHexString(key).AsMemory(), ct).ConfigureAwait(false);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_keyFilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private async Task<byte[]?> ReadKeyFromDbAsync(CancellationToken ct)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT key_hex FROM keystore WHERE scope = $scope";
        cmd.Parameters.AddWithValue("$scope", KeyScope);

        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            return null;

        var hex = reader.GetString(0).Trim();
        return hex.Length == KeySize * 2 ? Convert.FromHexString(hex) : null;
    }

    private async Task DeleteKeyFromDbAsync(CancellationToken ct)
    {
        using var connection = _connectionFactory.CreateConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM keystore WHERE scope = $scope";
        cmd.Parameters.AddWithValue("$scope", KeyScope);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string ComputeKeyHash(string key)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
