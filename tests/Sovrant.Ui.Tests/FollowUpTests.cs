using Sovrant.Rendering.FollowUps;
using Sovrant.Runtime.Conversation;
using Sovrant.Web.Components.Shared;

namespace Sovrant.Ui.Tests;

public sealed class FollowUpTests
{
    private static readonly string Reply = $"Usage-based pricing wins in August.\n\n```openui\n{FollowUpPrompt.Example}\n```";

    private static string Web(string reply, bool arriving = false) => string.Concat(new ReplyHtml().Render(reply, arriving));

    [Fact]
    public void The_example_the_model_is_given_reads_as_suggestions()
        => Assert.Equal(
            ["Which customers would pay more?", "Show it per customer", "Add December"],
            FollowUpReader.In(Reply));

    [Fact]
    public void Only_short_messages_that_run_no_command_are_offered_and_at_most_three()
    {
        var read = FollowUpReader.Read(
            $"root = FollowUps([\"/plan\", \" \", \"{new string('a', FollowUpReader.MaxLength + 1)}\", \"One\", \"One\", \"Two\", \"Three\", \"Four\"])");

        Assert.Equal(["One", "Two", "Three"], read);
    }

    [Theory]
    [InlineData("root = FollowUps(\"one\")")]
    [InlineData("root = FollowUps([")]
    [InlineData("root = Script(\"alert(1)\")")]
    [InlineData("")]
    public void Anything_else_offers_nothing(string source) => Assert.Empty(FollowUpReader.Read(source));

    [Fact]
    public void Copying_and_exporting_leave_the_suggestions_out()
    {
        Assert.Equal("Usage-based pricing wins in August.", FollowUpReader.Strip(Reply));
        Assert.Equal("Before.\n\n\n\nAfter.", FollowUpReader.Strip($"Before.\n\n```openui\n{FollowUpPrompt.Example}\n```\n\nAfter."));
        Assert.Equal("No suggestions here.", FollowUpReader.Strip("No suggestions here."));
    }

    [Theory]
    [InlineData("\n```", false)]
    [InlineData("", true)]
    public void The_suggestions_are_never_shown_as_code(string end, bool arriving)
    {
        var html = Web($"Done.\n\n```openui\n{FollowUpPrompt.Example}{end}", arriving);

        Assert.DoesNotContain("FollowUps", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Writing", html, StringComparison.Ordinal);
    }
}
