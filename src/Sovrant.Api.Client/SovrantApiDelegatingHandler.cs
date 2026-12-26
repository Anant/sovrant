using System.Net.Http.Headers;

namespace Sovrant.Client.Remote;

/// <summary>
/// Injects <c>Authorization: Bearer {token}</c> on every outgoing HTTP request
/// to the Sovrant server.
/// </summary>
public sealed class SovrantApiDelegatingHandler : DelegatingHandler
{
    private readonly SovrantRemoteOptions _options;
    private readonly RemoteConnectionState _connectionState;

    public SovrantApiDelegatingHandler(SovrantRemoteOptions options, RemoteConnectionState connectionState)
    {
        _options = options;
        _connectionState = connectionState;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_options.ApiToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiToken);

        if (!string.IsNullOrEmpty(_options.ForwardedFor))
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", _options.ForwardedFor);

        var response = await base.SendAsync(request, cancellationToken);

        // A wrong current password is also answered with 401, but the sign-in itself is still good.
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized
            && request.RequestUri?.AbsolutePath != RemoteIdentityService.ChangePasswordPath)
        {
            _connectionState.Status = ConnectionStatus.Disconnected;
            if (request.Headers.Authorization is not null && request.RequestUri?.AbsolutePath != RemoteIdentityService.LoginPath)
                _options.TokenRefused?.Invoke();
        }

        return response;
    }
}
