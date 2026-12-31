using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AGUI.Abstractions;
using Sovrant.Runtime.Permissions;
using Sovrant.Server.Hubs;
using Sovrant.Server.Routes;

namespace Sovrant.Server.Tests;

/// <summary>Phase 146 step 4: asking whoever can answer a turn.</summary>
public sealed class AsksTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    [Fact]
    public async Task A_question_waits_for_the_answer_of_the_connection_that_was_asked()
    {
        var approvals = new HubApprovals();
        ApprovalQuestion? asked = null;
        using var turn = HubApprovals.BeginTurn("mine", q => { asked = q; return true; }, CancellationToken.None, answersQuestions: true);

        var answer = approvals.AskAsync("Which colour?");

        Assert.Equal("Which colour?", asked!.Prompt);
        Assert.False(approvals.Answer("theirs", asked.QuestionId, new(ConfirmationDecision.AllowOnce, Text: "red")));
        Assert.True(approvals.Answer("mine", asked.QuestionId, new(ConfirmationDecision.AllowOnce, Text: "blue")));
        Assert.Equal("blue", await answer);
    }

    [Fact]
    public async Task An_app_that_shows_the_question_in_the_chat_is_not_made_to_wait()
    {
        var approvals = new HubApprovals();
        using var turn = HubApprovals.BeginTurn("web", _ => throw new InvalidOperationException("not sent"), CancellationToken.None);

        Assert.Equal("[Please reply in the chat to answer: Which?]", await approvals.AskAsync("Which?"));
    }

    [Fact]
    public async Task With_nobody_there_the_agent_is_told_so() =>
        Assert.Contains("not available", await new HubApprovals().AskAsync("Which?"), StringComparison.Ordinal);

    [Theory]
    [InlineData("resolved", """{"answer":"blue"}""", "blue")]
    [InlineData("cancelled", """{"answer":"blue"}""", null)]
    [InlineData("resolved", """{"approved":true}""", null)]
    public void An_AG_UI_question_is_answered_in_words(string status, string payload, string? text)
    {
        var question = new ApprovalQuestion("q", "AskUserQuestion", null, null, null, Prompt: "Which?");

        var answer = AgUiRoutes.AnswerTo(question, new AGUIResume { InterruptId = "q", Status = status, Payload = JsonDocument.Parse(payload).RootElement });

        Assert.Equal(text, answer.Text);
    }

    [Fact]
    public async Task Answering_what_was_not_asked_is_not_found_and_needs_a_token()
    {
        var client = factory.CreateClient();
        var url = new Uri("/v1/sessions/s1/asks/nothing", UriKind.Relative);
        using var body = new StringContent("""{"decision":"AllowOnce"}""", Encoding.UTF8, "application/json");

        using (var anonymous = await client.PostAsync(url, body))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.TestAdminToken);
        using var again = new StringContent("""{"decision":"AllowOnce"}""", Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(url, again);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
