using System.Net;
using System.Text;
using Sovrant.Client.Remote;

namespace Sovrant.Server.Tests.Auth;

/// <summary>Phase 158 — an app connected to a server really changes the password there, and says why when it can't.</summary>
public sealed class RemoteChangePasswordTests
{
    private static RemoteIdentityService Service(Server server, RemoteConnectionState? state = null)
    {
        var options = new SovrantRemoteOptions { Url = "http://server.test", ApiToken = "t" };
        return new RemoteIdentityService(new Factory(new SovrantApiDelegatingHandler(options, state ?? new RemoteConnectionState()) { InnerHandler = server }), options);
    }

    [Fact]
    public async Task SendsBothPasswords()
    {
        using var server = new Server(HttpStatusCode.OK, "{}");

        await Service(server).ChangePasswordAsync("me", "old-password", "new-password");

        Assert.Equal("/v1/auth/change-password", server.Path);
        Assert.Contains("\"currentPassword\":\"old-password\"", server.Body, StringComparison.Ordinal);
        Assert.Contains("\"newPassword\":\"new-password\"", server.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWrongCurrentPassword_IsSaid_AndDoesNotCountAsSignedOut()
    {
        using var server = new Server(HttpStatusCode.Unauthorized, "{\"error\":\"Current password is incorrect.\"}");
        var state = new RemoteConnectionState();
        var before = state.Status;

        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service(server, state).ChangePasswordAsync("me", "bad", "new-password"));

        Assert.Equal("Current password is incorrect.", ex.Message);
        Assert.Equal(before, state.Status);
    }

    [Fact]
    public async Task AWeakNewPassword_IsSaid()
    {
        using var server = new Server(HttpStatusCode.BadRequest, "{\"error\":\"New password must be at least 8 characters.\"}");

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => Service(server).ChangePasswordAsync("me", "old-password", "x"));

        Assert.Equal("New password must be at least 8 characters.", ex.Message);
    }

    [Fact]
    public async Task AnythingElse_IsNotReportedAsChanged()
    {
        using var server = new Server(HttpStatusCode.InternalServerError, "");

        await Assert.ThrowsAsync<HttpRequestException>(() => Service(server).ChangePasswordAsync("me", "old-password", "new-password"));
    }

    private sealed class Server(HttpStatusCode status, string answer) : HttpMessageHandler
    {
        public string? Path { get; private set; }
        public string Body { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri!.AbsolutePath;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { BaseAddress = new Uri("http://server.test") };
    }
}
