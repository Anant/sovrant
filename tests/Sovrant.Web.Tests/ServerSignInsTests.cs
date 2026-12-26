using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Mcp;
using Sovrant.Web.Auth;

namespace Sovrant.Web.Tests;

/// <summary>Phase 146 step 1 — a server token lives exactly as long as the browser sign-in it goes with.</summary>
public sealed class ServerSignInsTests
{
    private readonly Store _store = new();
    private readonly SignIns _signIns = new();
    private readonly Server _server = new();

    private ServerSignIns Create() => new(new Uri("http://server.test"), _store, _signIns,
        new WebSignInPolicySource(null), new Factory(_server), NullLogger<ServerSignIns>.Instance);

    [Fact]
    public async Task ASignInThatEnded_EndsItsTokenOnTheServer()
    {
        using var server = Create();
        await server.KeepAsync("a", "token-a", TestContext.Current.CancellationToken);
        _signIns.Status["a"] = WebSignInStatus.TimedOut;

        await server.SweepAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["POST /v1/auth/logout token-a"], _server.Calls);
        Assert.Null(await server.GetAsync("a", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ATokenTheServerRefuses_EndsTheSignIn()
    {
        using var server = Create();
        await server.KeepAsync("a", "token-a", TestContext.Current.CancellationToken);
        _server.Answer = HttpStatusCode.Unauthorized;

        await server.SweepAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a"], _signIns.Revoked);
        Assert.Null(await server.GetAsync("a", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AServerThatDoesNotAnswer_LeavesThingsForLater()
    {
        using var server = Create();
        await server.KeepAsync("a", "token-a", TestContext.Current.CancellationToken);
        _signIns.Status["a"] = WebSignInStatus.Revoked;
        _server.Down = true;

        await server.SweepAsync(TestContext.Current.CancellationToken);

        Assert.Equal("token-a", await server.GetAsync("a", TestContext.Current.CancellationToken));
    }

    private sealed class Server : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        public HttpStatusCode Answer { get; set; } = HttpStatusCode.OK;
        public bool Down { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Down) throw new HttpRequestException("down");
            Calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath} {request.Headers.Authorization?.Parameter}");
            return Task.FromResult(new HttpResponseMessage(Answer) { Content = new StringContent("{}") });
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Store : ICredentialStore
    {
        private readonly Dictionary<string, string> _values = [];
        public Task StoreAsync(string key, string value, CancellationToken ct = default) { _values[key] = value; return Task.CompletedTask; }
        public Task<string?> RetrieveAsync(string key, CancellationToken ct = default) => Task.FromResult(_values.GetValueOrDefault(key));
        public Task DeleteAsync(string key, CancellationToken ct = default) { _values.Remove(key); return Task.CompletedTask; }
    }

    private sealed class SignIns : IWebSignInService
    {
        public Dictionary<string, WebSignInStatus> Status { get; } = [];
        public List<string> Revoked { get; } = [];

        public Task<WebSignInCheck> CheckByIdAsync(string signInId, WebSignInPolicy policy, CancellationToken ct = default)
        {
            var now = DateTimeOffset.UtcNow;
            var signIn = new WebSignIn(signInId, "me", false, null, null, now, now, now.AddHours(1));
            return Task.FromResult(new WebSignInCheck(Status.GetValueOrDefault(signInId, WebSignInStatus.Valid), signIn, "user"));
        }

        public Task<bool> RevokeAsync(string signInId, string reason, CancellationToken ct = default) { Revoked.Add(signInId); return Task.FromResult(true); }
        public Task SaveAccountAsync(string userId, string role, CancellationToken ct = default) => Task.CompletedTask;
        public Task<(WebSignIn SignIn, string Token)> CreateAsync(string userId, bool remember, string? userAgent, string? ipAddress, WebSignInPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WebSignInCheck> CheckAsync(string token, WebSignInPolicy policy, bool touch, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WebSignIn>> ListActiveAsync(string userId, WebSignInPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WebSignIn>> ListAllActiveAsync(WebSignInPolicy policy, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> RevokeAllAsync(string userId, string reason, string? exceptSignInId = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
