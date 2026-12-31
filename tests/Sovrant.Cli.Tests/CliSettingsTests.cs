using Sovrant.Commands;
using Sovrant.Commands.Commands;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;

namespace Sovrant.Cli.Tests;

public sealed class CliSettingsTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("plan", true)]
    [InlineData("AcceptEdits", true)]
    [InlineData("plna", false)]
    [InlineData("2", false)]
    public void A_permission_mode_is_checked(string? value, bool accepted)
        => Assert.Equal(accepted, CliPermissions.ModeError(value) is null);

    [Fact]
    public async Task Asking_to_change_the_mode_says_how()
    {
        var command = new PermissionsCommand(new SovrantConfig());

        var result = await command.ExecuteAsync("plan", TestContext.Current.CancellationToken);

        Assert.Contains("--permission-mode Plan", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cost_shows_what_the_session_used()
    {
        var usage = new TokenUsageTracker();
        usage.Record(1200, 34);

        var result = await new CostCommand(usage).ExecuteAsync("", TestContext.Current.CancellationToken);

        Assert.Contains("1,200", result.Output, StringComparison.Ordinal);
        Assert.Contains("34", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_streaming_text_arrives_in_one_piece_before_each_tool()
    {
        var events = ReplyBuffer.JoinText(Turn(), TestContext.Current.CancellationToken);

        var seen = new List<string>();
        await foreach (var ev in events)
            seen.Add(ev is RuntimeEvent.TextChunk chunk ? chunk.Text : ev.GetType().Name);

        Assert.Equal(["one two", nameof(RuntimeEvent.ToolUseRequested), "three"], seen);
    }

    private static async IAsyncEnumerable<RuntimeEvent> Turn()
    {
        await Task.Yield();
        yield return new RuntimeEvent.TextChunk("one ");
        yield return new RuntimeEvent.TextChunk("two");
        yield return new RuntimeEvent.ToolUseRequested("id", "Read", default);
        yield return new RuntimeEvent.TextChunk("three");
    }
}
