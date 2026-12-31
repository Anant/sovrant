using System.Net.Http.Headers;
using System.Text.Json;
using Sovrant.Runtime.Auth;

namespace Sovrant.Client.Remote;

/// <summary>
/// <see cref="IIdentityService"/> adapter that calls the Sovrant server's auth endpoints.
/// Used by Desktop and CLI in remote mode so the existing login/register UI works unchanged.
/// </summary>
public sealed class RemoteIdentityService : IIdentityService
{
    private readonly HttpClient _http;
    private readonly SovrantRemoteOptions _options;

    public RemoteIdentityService(IHttpClientFactory httpClientFactory, SovrantRemoteOptions options)
    {
        _http = httpClientFactory.CreateClient("SovrantApi");
        _options = options;
    }

    public async Task<LoginResult> LoginAsync(string email, string password, bool issueToken = true, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(new { email, password });
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        var resp = await _http.PostAsync(new Uri(LoginPath, UriKind.Relative), content, ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            var errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var errMsg = TryExtractError(errBody) ?? $"Login failed ({(int)resp.StatusCode}).";
            return new LoginResult(false, null, null, null, errMsg);
        }

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var doc = JsonDocument.Parse(json);
        var token = doc.RootElement.TryGetProperty("token", out var t) ? t.GetString() : null;
        var userId = doc.RootElement.TryGetProperty("user_id", out var u) ? u.GetString() : null;
        var role = doc.RootElement.TryGetProperty("role", out var r) ? r.GetString() : "user";

        // Hot-swap the token into options so subsequent requests in this process are authenticated.
        if (!string.IsNullOrEmpty(token))
            _options.ApiToken = token;

        return new LoginResult(true, token, userId, role, null);
    }

    public async Task<RegisterResult> RegisterAsync(string email, string password, bool issueToken = true, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(new { email, password });
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        var resp = await _http.PostAsync(new Uri("/v1/auth/register", UriKind.Relative), content, ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            var errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var errMsg = TryExtractError(errBody) ?? $"Registration failed ({(int)resp.StatusCode}).";
            return new RegisterResult(false, null, null, null, errMsg);
        }

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var doc = JsonDocument.Parse(json);
        var token = doc.RootElement.TryGetProperty("token", out var t) ? t.GetString() : null;
        var userId = doc.RootElement.TryGetProperty("user_id", out var u) ? u.GetString() : null;
        var role = doc.RootElement.TryGetProperty("role", out var r) ? r.GetString() : null;
        var isPending = doc.RootElement.TryGetProperty("pending_approval", out var p) && p.GetBoolean();

        if (!string.IsNullOrEmpty(token))
            _options.ApiToken = token;

        return new RegisterResult(true, token, userId, role, null, isPending);
    }

    public async Task<bool> IsRegistrationOpenAsync(CancellationToken ct = default) =>
        (await SignInOptionsAsync(ct).ConfigureAwait(false)).RegistrationOpen;

    public async Task<bool> IsFirstRunAsync(CancellationToken ct = default) =>
        (await SignInOptionsAsync(ct).ConfigureAwait(false)).FirstRun;

    /// <summary>What the sign-in page shows before anyone is signed in.</summary>
    private async Task<(bool FirstRun, bool RegistrationOpen, bool ApprovalRequired)> SignInOptionsAsync(CancellationToken ct)
    {
        using var resp = await _http.GetAsync(new Uri("/v1/auth/sign-in-options", UriKind.Relative), ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        bool Read(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        return (Read("first_run"), Read("registration_open"), Read("approval_required"));
    }

    /// <summary>Ends the token this client holds. The id is the server's business, so it isn't needed.</summary>
    public async Task LogoutAsync(string tokenId, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(_options.ApiToken)) return;
        using var resp = await _http.PostAsync(new Uri("/v1/auth/logout", UriKind.Relative), content: null, ct).ConfigureAwait(false);
        _options.ApiToken = null;
    }

    /// <summary>Changes the signed-in person's password on the server, which then ends their sign-ins.</summary>
    /// <exception cref="UnauthorizedAccessException">The current password is wrong.</exception>
    /// <exception cref="ArgumentException">The server turned the new password down.</exception>
    public async Task ChangePasswordAsync(string userId, string currentPassword, string newPassword, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(new { currentPassword, newPassword });
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(new Uri(ChangePasswordPath, UriKind.Relative), content, ct).ConfigureAwait(false);
        if (resp.IsSuccessStatusCode) return;

        var error = TryExtractError(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        throw resp.StatusCode switch
        {
            System.Net.HttpStatusCode.Unauthorized => new UnauthorizedAccessException(error ?? "Current password is incorrect."),
            System.Net.HttpStatusCode.BadRequest => new ArgumentException(error ?? "The server didn't accept the new password."),
            System.Net.HttpStatusCode.TooManyRequests => new UnauthorizedAccessException("Too many tries. Wait a minute and try again."),
            _ => new HttpRequestException(error ?? $"The server answered {(int)resp.StatusCode}.", null, resp.StatusCode),
        };
    }

    internal const string ChangePasswordPath = "/v1/auth/change-password";
    internal const string LoginPath = "/v1/auth/login";

    // For admins. The server checks who is asking.
    public async Task<bool> IsApprovalRequiredAsync(CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync(new Uri("/v1/auth/approval/status", UriKind.Relative), ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            return (await SignInOptionsAsync(ct).ConfigureAwait(false)).ApprovalRequired;
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return doc.RootElement.TryGetProperty("approval_required", out var v) && v.ValueKind == JsonValueKind.True;
    }

    public async Task SetApprovalRequiredAsync(bool required, CancellationToken ct = default) =>
        (await PostAsync(required ? "/v1/auth/approval/enable" : "/v1/auth/approval/disable", ct).ConfigureAwait(false))
            .EnsureSuccessStatusCode().Dispose();

    public async Task SetRegistrationOpenAsync(bool open, CancellationToken ct = default) =>
        (await PostAsync(open ? "/v1/auth/registration/open" : "/v1/auth/registration/close", ct).ConfigureAwait(false))
            .EnsureSuccessStatusCode().Dispose();

    public async Task<bool> ApproveUserAsync(string userId, CancellationToken ct = default)
    {
        using var resp = await PostAsync(ServerApi.Path($"/v1/users/{userId}/approve"), ct).ConfigureAwait(false);
        return resp.IsSuccessStatusCode;
    }

    public async Task<string> GenerateResetTokenAsync(string targetUserId, CancellationToken ct = default)
    {
        using var resp = await PostAsync(ServerApi.Path($"/v1/users/{targetUserId}/reset-password"), ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException(TryExtractError(body) ?? $"The server answered {(int)resp.StatusCode}.");
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("reset_token").GetString() ?? string.Empty;
    }

    public async Task<ResetPasswordResult> UseResetTokenAsync(string plaintextToken, string newPassword, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(new { token = plaintextToken, newPassword });
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync(new Uri("/v1/auth/use-reset-token", UriKind.Relative), content, ct).ConfigureAwait(false);
        return resp.IsSuccessStatusCode
            ? new ResetPasswordResult(true, null)
            : new ResetPasswordResult(false, TryExtractError(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false)) ?? "That reset link didn't work.");
    }

    private Task<HttpResponseMessage> PostAsync(string path, CancellationToken ct) =>
        _http.PostAsync(new Uri(path, UriKind.Relative), content: null, ct);

    private static string? TryExtractError(string body)
    {
        try
        {
            var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e)) return e.GetString();
            if (doc.RootElement.TryGetProperty("message", out var m)) return m.GetString();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { /* not an error object */ }
        return null;
    }
}
