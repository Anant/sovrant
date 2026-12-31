using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Sovrant.Runtime.Mcp;

namespace Sovrant.Storage.Postgres;

/// <summary>
/// Postgres-backed credential store using the same AES-256-GCM encryption
/// as the SQLite implementation. The master key is kept in a locked-down file
/// outside the database (<c>~/.sovrant/credentials/.keystore</c> by default) so a
/// leaked database does not also leak the key. A key still in the DB keystore
/// table from a V039-era install is migrated to the file on first access and
/// then removed from the DB.
/// </summary>
internal sealed class PostgresCredentialStore : ICredentialStore, IDisposable
{
    private const int KeySize   = 32;
    private const int NonceSize = 12;
    private const int TagSize   = 16;
    private const string MasterKeyScope = "master";

    private const string UtcNow =
        "to_char(NOW() AT TIME ZONE 'UTC', 'YYYY-MM-DD\"T\"HH24:MI:SS.MS\"Z\"')";

    private readonly IPostgresConnectionFactory _factory;
    private readonly string? _keystorePath;
    private byte[]? _masterKey;
    private readonly SemaphoreSlim _keyInit = new(1, 1);

    public PostgresCredentialStore(IPostgresConnectionFactory factory, string? keystorePath = null)
    {
        _factory = factory;
        _keystorePath = keystorePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".sovrant", "credentials", ".keystore");
    }

    public async Task StoreAsync(string key, string value, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);

        var masterKey  = await GetOrCreateMasterKeyAsync(ct).ConfigureAwait(false);
        var plaintext  = Encoding.UTF8.GetBytes(value);
        var nonce      = new byte[NonceSize];
        RandomNumberGenerator.Fill(nonce);
        var tag        = new byte[TagSize];
        var ciphertext = new byte[plaintext.Length];

        using var aes = new AesGcm(masterKey, TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);

        var keyHash = ComputeKeyHash(key);
        using var conn = _factory.CreateConnection();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = $"""
            INSERT INTO credentials (key_hash, user_id, nonce, tag, ciphertext, updated_at)
            VALUES ($1, $2, $3, $4, $5, {UtcNow})
            ON CONFLICT (key_hash) DO UPDATE
                SET nonce = EXCLUDED.nonce, tag = EXCLUDED.tag,
                    ciphertext = EXCLUDED.ciphertext, updated_at = EXCLUDED.updated_at
            """;
        cmd.Parameters.AddWithValue(keyHash);
        cmd.Parameters.AddWithValue(Environment.GetEnvironmentVariable("SOVRANT_USER_ID") ?? Environment.UserName);
        cmd.Parameters.AddWithValue(nonce);
        cmd.Parameters.AddWithValue(tag);
        cmd.Parameters.AddWithValue(ciphertext);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<string?> RetrieveAsync(string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        var keyHash = ComputeKeyHash(key);
        using var conn = _factory.CreateConnection();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "SELECT nonce, tag, ciphertext FROM credentials WHERE key_hash = $1";
        cmd.Parameters.AddWithValue(keyHash);

        using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;

        var masterKey  = await GetOrCreateMasterKeyAsync(ct).ConfigureAwait(false);
        var nonce      = (byte[])reader["nonce"];
        var tag        = (byte[])reader["tag"];
        var ciphertext = (byte[])reader["ciphertext"];
        var plaintext  = new byte[ciphertext.Length];

        try
        {
            using var aes = new AesGcm(masterKey, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);
        }
        catch (AuthenticationTagMismatchException) { return null; }

        return Encoding.UTF8.GetString(plaintext);
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        var keyHash = ComputeKeyHash(key);
        using var conn = _factory.CreateConnection();
        using var cmd  = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM credentials WHERE key_hash = $1";
        cmd.Parameters.AddWithValue(keyHash);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public void Dispose() => _keyInit.Dispose();

    private async Task<byte[]> GetOrCreateMasterKeyAsync(CancellationToken ct)
    {
        if (_masterKey is not null) return _masterKey;
        await _keyInit.WaitAsync(ct).ConfigureAwait(false);
        try
        {
#pragma warning disable CA1508
            _masterKey ??= await LoadOrCreateKeyAsync(ct).ConfigureAwait(false);
#pragma warning restore CA1508
            return _masterKey;
        }
        finally { _keyInit.Release(); }
    }

    private async Task<byte[]> LoadOrCreateKeyAsync(CancellationToken ct)
    {
        // 1 — Authoritative source: the locked-down key file outside the DB.
        if (_keystorePath is not null && File.Exists(_keystorePath))
        {
            var hex = (await File.ReadAllTextAsync(_keystorePath, ct).ConfigureAwait(false)).Trim();
            if (hex.Length == KeySize * 2)
                return Convert.FromHexString(hex);
        }

        // 2 — Migrate a V039-era key out of the DB keystore table into the file.
        //     Only drop the DB copy once the file write succeeds.
        var dbKey = await TryLoadKeyFromDbAsync(ct).ConfigureAwait(false);
        if (dbKey is not null)
        {
            if (TryWriteKeyFile(dbKey))
                await DeleteKeyFromDbAsync(ct).ConfigureAwait(false);
            return dbKey;
        }

        // 3 — First run: generate a new key and persist it to the file.
        var newKey = new byte[KeySize];
        RandomNumberGenerator.Fill(newKey);
        if (!TryWriteKeyFile(newKey))
            throw new IOException($"Unable to write the credential key file at '{_keystorePath}'.");
        return newKey;
    }

    private bool TryWriteKeyFile(byte[] key)
    {
        if (_keystorePath is null)
            return false;
        try
        {
            var dir = Path.GetDirectoryName(_keystorePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(_keystorePath, Convert.ToHexString(key));

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(_keystorePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task DeleteKeyFromDbAsync(CancellationToken ct)
    {
        try
        {
            using var conn = _factory.CreateConnection();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM keystore WHERE scope = $1";
            cmd.Parameters.AddWithValue(MasterKeyScope);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (NpgsqlException) { /* best-effort — the file is already the source of truth */ }
    }

    private async Task<byte[]?> TryLoadKeyFromDbAsync(CancellationToken ct)
    {
        try
        {
            using var conn = _factory.CreateConnection();
            using var cmd  = conn.CreateCommand();
            cmd.CommandText = "SELECT key_hex FROM keystore WHERE scope = $1";
            cmd.Parameters.AddWithValue(MasterKeyScope);
            var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
            if (result is string hex && hex.Length == KeySize * 2)
                return Convert.FromHexString(hex);
            return null;
        }
        catch (NpgsqlException) { return null; }
    }

    private static string ComputeKeyHash(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash).ToUpperInvariant();
    }
}
