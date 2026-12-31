using System.Net.Http.Headers;
using Sovrant.Api.Auth;
using Sovrant.Runtime.Mcp;

namespace Sovrant.Cli;

/// <summary>What <c>sovrant logout</c> did about a sign-in to a server.</summary>
internal enum SignOutResult
{
    /// <summary>Nothing was stored.</summary>
    NotSignedIn,

    /// <summary>The server ended the session and the stored tokens are gone.</summary>
    SignedOut,

    /// <summary>The stored tokens are gone, but the server did not confirm that the session ended.</summary>
    ForgottenOnly,

    /// <summary>A token given to <c>connect --token</c> was removed here and still works on the server.</summary>
    TokenRemoved,
}

/// <summary>Signs the command line out of a Sovrant server.</summary>
internal static class ServerSignOut
{
    /// <summary>Where <c>sovrant login</c> keeps its session token.</summary>
    internal const string SessionTokenKey = "sovrant.cli.auth_token";

    internal static async Task<SignOutResult> RunAsync(ICredentialStore store, HttpClient server, CancellationToken ct)
    {
        var session = await store.RetrieveAsync(SessionTokenKey, ct).ConfigureAwait(false);
        var connection = await store.RetrieveAsync(CredentialKeys.RemoteApiToken, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(session) && string.IsNullOrEmpty(connection))
            return SignOutResult.NotSignedIn;

        // Only a session from "login" is ended on the server. A token the person supplied may be used elsewhere.
        var result = SignOutResult.TokenRemoved;
        if (!string.IsNullOrEmpty(session))
        {
            result = await EndSessionAsync(server, session, ct).ConfigureAwait(false)
                ? SignOutResult.SignedOut
                : SignOutResult.ForgottenOnly;
        }

        await store.DeleteAsync(SessionTokenKey, ct).ConfigureAwait(false);
        await store.DeleteAsync(CredentialKeys.RemoteApiToken, ct).ConfigureAwait(false);
        return result;
    }

    private static async Task<bool> EndSessionAsync(HttpClient server, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/v1/auth/logout", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var response = await server.SendAsync(request, ct).ConfigureAwait(false);
            // 401: the server no longer accepts the token, so there is no session left to end.
            return response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.Unauthorized;
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }
    }
}
