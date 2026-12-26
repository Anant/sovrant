namespace Sovrant.Cli.Tests;

public sealed class SovrantInputReaderTests
{
    [Fact]
    public void Piped_input_reports_its_end()
    {
        using var input = new StringReader("hi\n\n");

        Assert.Equal("hi", SovrantInputReader.ReadRedirected(input).Text);
        Assert.False(SovrantInputReader.ReadRedirected(input).EndOfInput); // an empty line is not the end
        Assert.True(SovrantInputReader.ReadRedirected(input).EndOfInput);
    }
}
