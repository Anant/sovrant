using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Client.Remote;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Users;

namespace Sovrant.Server.Tests.Auth;

/// <summary>Phase 146 step 1 — what Server offers a Web in front of it, and the client Web uses per person.</summary>
public sealed class SignInThroughServerTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    [Fact]
    public async Task SignInOptions_AreReadableBeforeSigningIn()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/v1/auth/sign-in-options", UriKind.Relative), TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        foreach (var name in new[] { "first_run", "registration_open", "approval_required" })
            Assert.True(body.RootElement.TryGetProperty(name, out _), name);
    }

    [Fact]
    public async Task AnAdmin_CanDeleteSomeoneForGood_ButNotThemselves()
    {
        var users = factory.Services.GetRequiredService<IUserService>();
        var admin = await users.CreateAsync(role: "admin", ct: TestContext.Current.CancellationToken);
        var other = await users.CreateAsync(ct: TestContext.Current.CancellationToken);
        var token = await factory.Services.GetRequiredService<ITokenService>().IssueAsync(admin.UserId, "test", ct: TestContext.Current.CancellationToken);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Plaintext);

        using var self = await client.DeleteAsync(new Uri($"/v1/users/{admin.UserId}?permanent=true", UriKind.Relative), TestContext.Current.CancellationToken);
        using var deleted = await client.DeleteAsync(new Uri($"/v1/users/{other.UserId}?permanent=true", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Null(await users.GetAsync(other.UserId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EachScope_SendsItsOwnToken()
    {
        var seen = new List<string?>();
        var services = new ServiceCollection().AddLogging();
        services.AddScoped<Person>();
        services.AddSovrantClientPerUser(sp => new SovrantRemoteOptions { Url = "http://server.test", ApiToken = sp.GetRequiredService<Person>().Token });
        services.AddHttpClient("SovrantApi").ConfigurePrimaryHttpMessageHandler(() => new Recorder(seen));
        await using var provider = services.BuildServiceProvider(validateScopes: true);

        foreach (var token in new[] { "first", "second" })
        {
            await using var scope = provider.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<Person>().Token = token;
            await scope.ServiceProvider.GetRequiredService<IUserService>().GetAsync("me", TestContext.Current.CancellationToken);
        }

        Assert.Equal(["first", "second"], seen);
    }

    private sealed class Person { public string? Token { get; set; } }

    private sealed class Recorder(List<string?> seen) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            seen.Add(request.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
