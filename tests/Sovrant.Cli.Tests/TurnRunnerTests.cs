using Spectre.Console;

namespace Sovrant.Cli.Tests;

public sealed class TurnRunnerTests
{
    [Theory]
    [InlineData("function f() { return 1; }")]
    [InlineData("{")]
    [InlineData("{0} and {1}, and [bold] is not markup")]
    public void Reply_text_is_written_as_it_is(string reply)
    {
        var before = AnsiConsole.Console;
        using var output = new StringWriter();
        try
        {
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = AnsiSupport.No,
                Out = new AnsiConsoleOutput(output),
            });
            AnsiConsole.Profile.Width = 200;

            TurnRunner.WriteReplyText(reply);

            Assert.Equal(reply, output.ToString());
        }
        finally
        {
            AnsiConsole.Console = before;
        }
    }
}
