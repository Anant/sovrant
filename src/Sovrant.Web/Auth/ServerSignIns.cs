using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Sovrant.Client.Remote;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Mcp;

namespace Sovrant.Web.Auth;

/// <summary>
/// For a Web connected to a server: the server token that goes with each browser's sign-in, kept
/// encrypted in this app's store. A token ends on the server when its sign-in ends here, and a sign-in
/// ends here when the server stops accepting its token.
/// </summary>
public sealed class ServerSignIns(
    Uri server,
    ICredentialStore store,
    IWebSignInService signIns,
    WebSignInPolicySource policy,
    IHttpClientFactory httpClientFactory,
    ILogger<ServerSignIns> logger) : IDisposable
{
    private const string IndexKey = "web.server_sign_ins";

    private readonly ConcurrentDictionary<string, string> _tokens = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _index = new(1, 1);

    /// <summary>The server this app is connected to.</summary>
    public Uri Server => server;

    /// <summary>Keeps the token the server gave for a new sign-in.</summary>
    public async Task KeepAsync(string signInId, string token, CancellationToken ct = default)
    {
        await store.StoreAsync(Key(signInId), token, ct).ConfigureAwait(false);
        await ChangeIndexAsync(ids => ids.Add(signInId), ct).ConfigureAwait(false);
        _tokens[signInId] = token;
    }

    /// <summary>The sign-in's token, or null when there is none.</summary>
    public async Task<string?> GetAsync(string signInId, CancellationToken ct = default)
    {
        if (_tokens.TryGetValue(signInId, out var token)) return token;
        token = await store.RetrieveAsync(Key(signInId), ct).ConfigureAwait(false);
        if (token is not null) _tokens[signInId] = token;
        return token;
    }

    /// <summary>The token already read by <see cref="GetAsync"/>, which the sign-in check does on every request.</summary>
    public string? Peek(string signInId) => _tokens.GetValueOrDefault(signInId);

    /// <summary>The server refused the token (the account was disabled, or its password changed): sign the browser out.</summary>
    public async Task RefusedAsync(string signInId, CancellationToken ct = default)
    {
        await signIns.RevokeAsync(signInId, WebSignInRevokeReasons.Admin, ct).ConfigureAwait(false);
        await ForgetAsync(signInId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Ends on the server every token whose sign-in has ended here (signed out, revoked, timed out),
    /// and ends here every sign-in the server no longer accepts. An unreachable server is tried again later.
    /// </summary>
    public async Task SweepAsync(CancellationToken ct = default)
    {
        foreach (var signInId in await ReadIndexAsync(ct).ConfigureAwait(false))
        {
            var token = await GetAsync(signInId, ct).ConfigureAwait(false);
            if (token is null)
            {
                await ForgetAsync(signInId, ct).ConfigureAwait(false);
                continue;
            }

            var check = await signIns.CheckByIdAsync(signInId, policy.Current, ct).ConfigureAwait(false);
            try
            {
                if (check.IsValid && check.SignIn is { } signIn)
                    await CheckWithServerAsync(signIn, token, ct).ConfigureAwait(false);
                else
                    await EndOnServerAsync(signInId, token, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "The server did not answer while checking sign-ins");
                return;
            }
        }
    }

    // Is the token still good, and has the person's role changed?
    private async Task CheckWithServerAsync(WebSignIn signIn, string token, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "/v1/auth/me", token, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await RefusedAsync(signIn.SignInId, ct).ConfigureAwait(false);
            return;
        }
        if (!response.IsSuccessStatusCode) return;
        using var me = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (me.RootElement.TryGetProperty("role", out var role) && role.GetString() is { Length: > 0 } name)
            await signIns.SaveAccountAsync(signIn.UserId, name, ct).ConfigureAwait(false);
    }

    private async Task EndOnServerAsync(string signInId, string token, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, "/v1/auth/logout", token, ct).ConfigureAwait(false);
        // Refused means it has ended already. Anything else is tried again at the next sweep.
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.Unauthorized)
            await ForgetAsync(signInId, ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, CancellationToken ct)
    {
        using var client = httpClientFactory.CreateClient();
        using var request = new HttpRequestMessage(method, new Uri(server, path));
        request.Headers.Authorization = new("Bearer", token);
        return await client.SendAsync(request, ct).ConfigureAwait(false);
    }

    private async Task ForgetAsync(string signInId, CancellationToken ct)
    {
        _tokens.TryRemove(signInId, out _);
        await store.DeleteAsync(Key(signInId), ct).ConfigureAwait(false);
        await ChangeIndexAsync(ids => ids.Remove(signInId), ct).ConfigureAwait(false);
    }

    // The store can't list its keys, so the sign-ins that have a token are listed under one of their own.
    private async Task<HashSet<string>> ReadIndexAsync(CancellationToken ct) =>
        new((await store.RetrieveAsync(IndexKey, ct).ConfigureAwait(false) ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    private async Task ChangeIndexAsync(Func<HashSet<string>, bool> change, CancellationToken ct)
    {
        await _index.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var ids = await ReadIndexAsync(ct).ConfigureAwait(false);
            if (change(ids))
                await store.StoreAsync(IndexKey, string.Join(',', ids), ct).ConfigureAwait(false);
        }
        finally { _index.Release(); }
    }

    private static string Key(string signInId) => "web.server_token." + signInId;

    public void Dispose() => _index.Dispose();

    /// <summary>The options for one tab or request: the server, and the signed-in person's token.</summary>
    internal SovrantRemoteOptions OptionsFor(string? signInId, string? browserAddress) => new()
    {
        Url = server.ToString(),
        ApiToken = signInId is null ? null : Peek(signInId),
        ForwardedFor = browserAddress,
        TokenRefused = signInId is null ? null : () => _ = RefusedAsync(signInId),
    };
}

/// <summary>Sweeps <see cref="ServerSignIns"/> once a minute, so idle and timed-out sign-ins end on the server too.</summary>
internal sealed class ServerSignInSweeper(ServerSignIns server, ILogger<ServerSignInSweeper> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            do
            {
                try
                {
                    await server.SweepAsync(stoppingToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // one bad sweep must not stop the next
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Checking server sign-ins failed");
                }
#pragma warning restore CA1031
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
