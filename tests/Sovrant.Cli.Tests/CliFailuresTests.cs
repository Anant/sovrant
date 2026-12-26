using System.Net;

namespace Sovrant.Cli.Tests;

public sealed class CliFailuresTests
{
    [Fact]
    public void An_error_is_reported_without_its_stack_trace()
    {
        using var error = new StringWriter();

        var exitCode = CliFailures.Report(new InvalidOperationException("Provider 'x' is not configured."), error, withDetail: false);

        Assert.Equal(1, exitCode);
        Assert.Equal("Error: Provider 'x' is not configured." + Environment.NewLine, error.ToString());
    }

    [Fact]
    public void Stopping_a_command_is_not_an_error()
    {
        using var error = new StringWriter();

        Assert.Equal(130, CliFailures.Report(new OperationCanceledException(), error, withDetail: false));
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData("notaurl")]
    [InlineData("localhost:5200")]
    [InlineData("ftp://my-server")]
    public async Task Connect_refuses_what_is_not_a_web_address(string url)
    {
        using var http = new HttpClient(new Answers(HttpStatusCode.OK));

        var problem = await ServerAddress.CheckAsync(url, http, TestContext.Current.CancellationToken);

        Assert.Contains("isn't a server address", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connect_accepts_a_server_that_answers()
    {
        using var http = new HttpClient(new Answers(HttpStatusCode.OK));

        Assert.Null(await ServerAddress.CheckAsync("http://my-server:5200", http, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Connect_refuses_an_address_that_is_not_a_Sovrant_server()
    {
        using var http = new HttpClient(new Answers(HttpStatusCode.NotFound));

        var problem = await ServerAddress.CheckAsync("http://my-server", http, TestContext.Current.CancellationToken);

        Assert.Contains("404", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Connect_says_when_nothing_answers()
    {
        using var http = new HttpClient(new Answers(null));

        var problem = await ServerAddress.CheckAsync("http://my-server", http, TestContext.Current.CancellationToken);

        Assert.Contains("Couldn't reach a server", problem, StringComparison.Ordinal);
    }

    private sealed class Answers(HttpStatusCode? status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => status is { } code
                ? Task.FromResult(new HttpResponseMessage(code))
                : throw new HttpRequestException("Connection refused");
    }
}
