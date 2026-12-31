using System.Net;

namespace Sovrant.Cli.Tests;

public sealed class ConnectedModeTests
{
    [Theory]
    [InlineData("/help", false, false)]
    [InlineData("/clear", false, true)]
    [InlineData("/exit", true, false)]
    public async Task The_connected_commands_work(string input, bool exits, bool clears)
    {
        var result = await ConnectedMode.Commands().TryDispatchAsync(input);

        Assert.NotNull(result);
        Assert.Equal(exits, result.ShouldExit);
        Assert.Equal(clears, result.ShouldClearHistory);
    }

    [Fact]
    public async Task A_command_for_this_computer_says_it_is_unknown()
    {
        var result = await ConnectedMode.Commands().TryDispatchAsync("/config");

        Assert.Contains("Unknown command", result!.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_refused_sign_in_says_how_to_sign_in()
    {
        var ex = new HttpRequestException("401", null, HttpStatusCode.Unauthorized);

        Assert.Contains("sovrant login", ConnectedMode.Explain(ex, "http://team:5200"), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unreachable_server_is_named()
    {
        var explanation = ConnectedMode.Explain(new HttpRequestException("Connection refused"), "http://team:5200");

        Assert.Equal("Couldn't reach the server at http://team:5200: Connection refused", explanation);
    }

    [Fact]
    public void Other_failures_are_left_alone() =>
        Assert.Null(ConnectedMode.Explain(new InvalidOperationException("bug"), "http://team:5200"));
}
