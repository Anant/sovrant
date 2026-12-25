using Sovrant.Rendering.Forms;
using Sovrant.Runtime.Conversation;
using Sovrant.Web.Components.Shared;

namespace Sovrant.Ui.Tests;

public sealed class FormTests
{
    private static ReplyForm Read(string source) => Assert.IsType<ReplyForm>(FormReader.Read(source));

    private static Dictionary<string, string> Filled(ReplyForm form)
    {
        var values = form.Defaults();
        values["to"] = "finance@example.com";
        return values;
    }

    private static string Web(string reply, bool arriving = false) => string.Concat(new ReplyHtml().Render(reply, arriving));

    [Fact]
    public void The_example_the_model_is_given_reads_as_a_form()
    {
        var form = Read(FormPrompt.Example);

        Assert.Equal("Details for the dry run", form.Title);
        Assert.Equal(
            [FormFieldKind.Choice, FormFieldKind.Choice, FormFieldKind.Email, FormFieldKind.Check],
            form.Fields.Select(f => f.Kind));
        Assert.Equal("Pilot group", form.Defaults()["group"]);
        Assert.Equal("November 2026", form.Defaults()["month"]);
    }

    [Theory]
    [InlineData("TextField(\"p\", \"Password\")")]
    [InlineData("TextField(\"p\", \"API key\")")]
    [InlineData("TextField(\"p\", \"Secret\", \"password\")")]
    public void A_form_that_asks_for_a_secret_shows_no_fields_and_sends_nothing(string field)
    {
        var form = Read($"root = Form(\"Sign in\", [p])\np = {field}");

        Assert.True(form.AsksForSecrets);
        Assert.Empty(form.Fields);
        Assert.False(form.CanSend(form.Defaults()));
        Assert.Null(form.Answers("Sign in:"));
    }

    [Fact]
    public void Answers_go_out_as_words_and_read_back()
    {
        var form = Read(FormPrompt.Example);
        var message = form.Message(Filled(form));

        Assert.Equal(
            "Details for the dry run:\n- Billing month: November 2026\n- Customers: Pilot group\n" +
            "- Send the report to: finance@example.com\n- Include customers with no usage: Yes",
            message);
        Assert.Equal("finance@example.com", form.Answers(message)!["to"]);
        Assert.Null(form.Answers("Use the pilot group."));
    }

    [Fact]
    public void Answers_are_checked_before_they_can_be_sent()
    {
        var form = Read(FormPrompt.Example);
        var values = form.Defaults();

        Assert.False(form.CanSend(values));
        values["to"] = "finance";
        Assert.False(form.CanSend(values));
        values["to"] = "finance@example.com";
        Assert.True(form.CanSend(values));
    }

    [Fact]
    public void A_form_is_open_until_the_next_message()
    {
        var form = Read(FormPrompt.Example);

        Assert.Equal(FormState.Arriving, form.State(arriving: true, nextMessage: null));
        Assert.Equal(FormState.Open, form.State(arriving: false, nextMessage: null));
        Assert.Equal(FormState.Sent, form.State(arriving: false, form.Message(Filled(form))));
        Assert.Equal(FormState.Passed, form.State(arriving: false, "Never mind."));
    }

    [Fact]
    public void Only_the_answers_to_a_reply_s_own_form_are_shown_in_its_card()
    {
        var form = Read(FormPrompt.Example);
        var reply = $"I need a few details.\n\n```openui\n{FormPrompt.Example}\n```";

        Assert.True(FormReader.IsAnswerTo(reply, form.Message(Filled(form))));
        Assert.False(FormReader.IsAnswerTo(reply, "Never mind."));
        Assert.False(FormReader.IsAnswerTo("No form here.", form.Message(Filled(form))));
    }

    [Fact]
    public void A_half_filled_form_is_kept_until_it_is_cleared()
    {
        var form = Read(FormPrompt.Example);
        var drafts = new FormDrafts();
        drafts.For("chat", "source", form)["to"] = "finance@example.com";

        Assert.Equal("finance@example.com", drafts.For("chat", "source", form)["to"]);
        Assert.Equal(string.Empty, drafts.For("other chat", "source", form)["to"]);
        drafts.Clear("chat", "source");
        Assert.Equal(string.Empty, drafts.For("chat", "source", form)["to"]);
    }

    [Fact]
    public void A_web_reply_leaves_a_place_for_the_form_and_not_its_source()
    {
        var parts = new ReplyHtml().Render($"Here.\n\n```openui\n{FormPrompt.Example}\n```", arriving: false).ToList();

        var form = Assert.Single(parts, p => p.StartsWith(ReplyHtml.FormMarker));
        Assert.StartsWith("root = Form(", form[1..], StringComparison.Ordinal);
        Assert.DoesNotContain("code-block-wrapper", string.Concat(parts), StringComparison.Ordinal);
    }

    [Fact]
    public void A_half_written_form_says_it_is_being_written()
    {
        var html = Web("```openui\nroot = Form(\"Details\", [a", arriving: true);

        Assert.Contains(FormText.Writing, html, StringComparison.Ordinal);
        Assert.DoesNotContain("root = Form", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reply_cannot_fake_the_place_of_a_form()
    {
        var parts = new ReplyHtml().Render($"{ReplyHtml.FormMarker}{FormPrompt.Example}", arriving: false);

        Assert.DoesNotContain(parts, p => p.StartsWith(ReplyHtml.FormMarker));
    }
}
