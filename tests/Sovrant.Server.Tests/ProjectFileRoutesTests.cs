using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Users;

namespace Sovrant.Server.Tests;

/// <summary>Phase 146 step 2 — the files of a project's code folders, through the Server.</summary>
public sealed class ProjectFileRoutesTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/v1/projects/no-such-project/files")]
    [InlineData("/v1/projects/no-such-project/files/content?folder=/etc&path=passwd")]
    [InlineData("/v1/projects/no-such-project/files/zip?folder=/etc")]
    public async Task AProjectThatIsNotThere_ShowsNothing(string url)
    {
        var user = await factory.Services.GetRequiredService<IUserService>().CreateAsync(ct: Ct);
        var token = await factory.Services.GetRequiredService<ITokenService>().IssueAsync(user.UserId, "test", ct: Ct);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Plaintext);

        using var response = await client.GetAsync(new Uri(url, UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
