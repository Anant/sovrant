using System.Net;
using Sovrant.Api.Auth;
using Sovrant.Runtime.Mcp;

namespace Sovrant.Cli.Tests;

public sealed class ServerSignOutTests
{
    [Fact]
    public async Task Ends_the_session_and_forgets_both_tokens()
    {
        var store = Store((ServerSignOut.SessionTokenKey, "s1"), (CredentialKeys.RemoteApiToken, "s1"));
        var server = new FakeServer(HttpStatusCode.OK);

        var result = await ServerSignOut.RunAsync(store, server.Client, CancellationToken.None);

        Assert.Equal(SignOutResult.SignedOut, result);
        Assert.Equal(["POST /v1/auth/logout s1"], server.Requests);
        Assert.Empty(store.Values);
    }

    [Fact]
    public async Task Forgets_the_tokens_when_the_server_does_not_answer()
    {
        var store = Store((ServerSignOut.SessionTokenKey, "s1"));

        var result = await ServerSignOut.RunAsync(store, new FakeServer(null).Client, CancellationToken.None);

        Assert.Equal(SignOutResult.ForgottenOnly, result);
        Assert.Empty(store.Values);
    }

    [Fact]
    public async Task Does_not_revoke_a_token_the_person_supplied()
    {
        var store = Store((CredentialKeys.RemoteApiToken, "mine"));
        var server = new FakeServer(HttpStatusCode.OK);

        var result = await ServerSignOut.RunAsync(store, server.Client, CancellationToken.None);

        Assert.Equal(SignOutResult.TokenRemoved, result);
        Assert.Empty(server.Requests);
        Assert.Empty(store.Values);
    }

    [Fact]
    public async Task Says_when_there_is_nothing_to_sign_out_of()
    {
        var result = await ServerSignOut.RunAsync(Store(), new FakeServer(HttpStatusCode.OK).Client, CancellationToken.None);

        Assert.Equal(SignOutResult.NotSignedIn, result);
    }

    private static MemoryStore Store(params (string Key, string Value)[] entries)
    {
        var store = new MemoryStore();
        foreach (var (key, value) in entries)
            store.Values[key] = value;
        return store;
    }

    private sealed class MemoryStore : ICredentialStore
    {
        public Dictionary<string, string> Values { get; } = [];

        public Task<string?> RetrieveAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(Values.GetValueOrDefault(key));

        public Task StoreAsync(string key, string value, CancellationToken ct = default)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string key, CancellationToken ct = default)
        {
            Values.Remove(key);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeServer(HttpStatusCode? answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        public HttpClient Client => new(this) { BaseAddress = new Uri("http://server.test") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (answer is not { } status)
                throw new HttpRequestException("unreachable");
            Requests.Add($"{request.Method} {request.RequestUri!.AbsolutePath} {request.Headers.Authorization?.Parameter}");
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }
}
