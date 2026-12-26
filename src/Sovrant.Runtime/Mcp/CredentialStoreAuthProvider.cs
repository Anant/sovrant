using Sovrant.Api.Auth;
using Sovrant.Runtime.Config;

namespace Sovrant.Runtime.Mcp;

/// <summary>
/// <see cref="IAuthProvider"/> that resolves the primary LLM API key from the encrypted
/// credential store on every request. API keys are never read from environment variables.
/// </summary>
/// <remarks>
/// The store value is read once and cached after the first successful read. Call
/// <see cref="Invalidate"/> after writing a new key via the settings UI or CLI.
/// </remarks>
public sealed class CredentialStoreAuthProvider : IAuthProvider, IBaseUrlOverride
{
    private readonly ICredentialStore _store;
    private readonly string _credentialKey;
    private readonly string _fallback;
    private readonly SovrantConfig? _config;
    private string? _cachedStoreValue;

    public CredentialStoreAuthProvider(ICredentialStore store, string credentialKey, string fallback, SovrantConfig? config = null)
    {
        _config = config;
        _store = store;
        _credentialKey = credentialKey;
        _fallback = fallback ?? string.Empty;
    }

    /// <summary>
    /// The address of the configured provider (the person's profile, or <c>LLM_BASE_URL</c>), or null when
    /// none is configured.
    /// </summary>
    public Uri? BaseUrl => _config?.BaseUrl;

    /// <inheritdoc/>
    public async ValueTask<string> GetAuthHeaderAsync(CancellationToken ct)
    {
        // Switched off: there is no address the stored key is known to belong to, so it isn't sent.
        if (_config?.InactiveProviderReason is not null)
            return string.Empty;

        // The configured provider's key goes with its address.
        if (!string.IsNullOrEmpty(_config?.ApiKey))
            return _config.ApiKey;

        if (_cachedStoreValue is null)
        {
            try
            {
                _cachedStoreValue = await _store.RetrieveAsync(_credentialKey, ct).ConfigureAwait(false)
                    ?? string.Empty;
            }
            catch (Exception ex) when (ex is InvalidOperationException
                or System.Data.Common.DbException
                or IOException
                or UnauthorizedAccessException)
            {
                // Store unavailable (e.g. DB not yet migrated) — fall through to the static value.
                _cachedStoreValue = string.Empty;
            }
        }

        return !string.IsNullOrEmpty(_cachedStoreValue) ? _cachedStoreValue : _fallback;
    }

    /// <summary>
    /// Drops the cached store value so the next request re-reads from the credential store.
    /// Call this after writing a new value via <c>sovrant auth set</c> or the settings UI.
    /// </summary>
    public void Invalidate() => _cachedStoreValue = null;
}
