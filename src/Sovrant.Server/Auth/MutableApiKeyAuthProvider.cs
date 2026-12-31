using Sovrant.Api.Auth;
using Sovrant.Runtime.Mcp;
using Sovrant.Server.ServerConfig;

namespace Sovrant.Server.Auth;

/// <summary>
/// An <see cref="IAuthProvider"/> that reads the LLM API key from the encrypted
/// <see cref="ICredentialStore"/> under the well-known key
/// <see cref="LlmApiKeyCredentialKey"/>. The decrypted value is cached briefly,
/// so the hot path doesn't hit disk per LLM call and a changed key is picked up without a restart.
/// </summary>
internal sealed class MutableApiKeyAuthProvider : IAuthProvider, IBaseUrlOverride
{
    /// <summary>Storage key used by the server to persist the LLM API key.</summary>
    public const string LlmApiKeyCredentialKey = CredentialKeys.LlmApiKey;

    private readonly ICredentialStore _store;
    private static readonly TimeSpan s_cacheFor = TimeSpan.FromSeconds(30);
    private readonly TimeProvider _time;
    private volatile Cached? _cached;

    private sealed record Cached(string Value, long ReadAt);

    private readonly MutableServerConfig _config;

    public MutableApiKeyAuthProvider(ICredentialStore store, MutableServerConfig config, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _store = store;
        _config = config;
    }

    /// <summary>The provider the server is set up for. Without this every request went to api.openai.com.</summary>
    public Uri? BaseUrl => Uri.TryCreate(_config.LlmBaseUrl, UriKind.Absolute, out var url) ? url : null;

    /// <inheritdoc/>
    public async ValueTask<string> GetAuthHeaderAsync(CancellationToken ct)
    {
        if (_cached is { } cached && _time.GetElapsedTime(cached.ReadAt) < s_cacheFor)
            return cached.Value;

        var value = await _store.RetrieveAsync(LlmApiKeyCredentialKey, ct).ConfigureAwait(false) ?? string.Empty;
        _cached = new Cached(value, _time.GetTimestamp());
        return value;
    }
}
