using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AGUI.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.AgUi;
using Sovrant.Server.Routes;

namespace Sovrant.Server.Tests;

/// <summary>Phase 163: the AG-UI route and what it says about a turn.</summary>
public sealed class AgUiTests(SovrantWebAppFactory factory) : IClassFixture<SovrantWebAppFactory>
{
    private const string Body = """{"threadId":"ag-1","runId":"r1","messages":[{"id":"m1","role":"user","content":"hello"}],"tools":[],"context":[],"state":{},"forwardedProps":{}}""";

    private static readonly RuntimeEvent[] s_events =
    [
        new RuntimeEvent.ModelSelected("m", "p"), new RuntimeEvent.EngineUnavailable("e"), new RuntimeEvent.TextChunk("hi"),
        new RuntimeEvent.ToolUseRequested("t", "Read", JsonDocument.Parse("{}").RootElement), new RuntimeEvent.ToolResult("t", "Read", "ok", false),
        new RuntimeEvent.ViewOffered("t", null!), new RuntimeEvent.TurnComplete("stop", 1, 1), new RuntimeEvent.TurnCost(0.1m, "x"),
        new RuntimeEvent.PermissionDenied("Bash", "no"), new RuntimeEvent.RuntimeError("bad"),
        new RuntimeEvent.ArtifactWritten("/srv/secret/a.md", "md", 1, null, "r", "w", "p"),
        new RuntimeEvent.AuthRequired("s", new Uri("https://example.com")), new RuntimeEvent.IntentNarrated("n"),
        new RuntimeEvent.ClarificationNeeded("which?"), new RuntimeEvent.PlanPresented("p1", "plan", true),
        new RuntimeEvent.PlanApproved("p1"), new RuntimeEvent.PlanRejected("p1", null), new RuntimeEvent.StepProgress(1, 2, "do", "started"),
        new RuntimeEvent.PlanUpdated([new PlanStep("a")]), new RuntimeEvent.HistoryCompacted(3),
        new RuntimeEvent.CodeChecks("/srv/secret", Sovrant.Runtime.Checks.CodeChecksState.Passed, []),
        new RuntimeEvent.InstructionsFollowed("/srv/secret", "AGENTS.md", "text", false), new RuntimeEvent.ReplyLimitReached("turns"),
        new RuntimeEvent.ToolGroupNeeded("documents", "Documents"),
        new RuntimeEvent.AgentSpawned("a", "n", "r"), new RuntimeEvent.AgentCompleted("a", "n", "o"), new RuntimeEvent.AgentFailed("a", "n", "e"),
    ];

    [Fact]
    public void Every_runtime_event_is_sent_or_dropped_on_purpose()
    {
        var all = typeof(RuntimeEvent).GetNestedTypes().Where(t => t.IsSubclassOf(typeof(RuntimeEvent))).ToHashSet();
        Assert.Equal(all.Count, s_events.Select(e => e.GetType()).Distinct().Count());

        foreach (var ev in s_events)
        {
            // A failure ends the run with RUN_ERROR instead of going through the mapper.
            if (ev.Failure is not null || AgUiMapper.Dropped.Contains(ev.GetType())) continue;
            var mapper = new AgUiMapper();
            if (ev is RuntimeEvent.TurnComplete) _ = mapper.Map(new RuntimeEvent.TextChunk("x")).ToList();
            if (ev is RuntimeEvent.StepProgress) Assert.IsType<StepStartedEvent>(Assert.Single(mapper.Map(ev)));
            else Assert.NotEmpty(mapper.Map(ev));
        }
    }

    [Fact]
    public void Nothing_is_left_open_and_no_server_path_is_sent()
    {
        var mapper = new AgUiMapper();
        var sent = s_events.Where(e => e.Failure is null && e is not RuntimeEvent.TurnComplete).SelectMany(mapper.Map).ToList();
        sent.AddRange(mapper.Close());

        Assert.Equal(sent.OfType<TextMessageStartEvent>().Count(), sent.OfType<TextMessageEndEvent>().Count());
        Assert.Equal(sent.OfType<ToolCallStartEvent>().Count(), sent.OfType<ToolCallEndEvent>().Count());
        Assert.Equal(sent.OfType<StepStartedEvent>().Count(), sent.OfType<StepFinishedEvent>().Count());
        Assert.DoesNotContain(sent, e => JsonSerializer.Serialize(e, AGUIJsonSerializerContext.Default.BaseEvent).Contains("srv", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("resolved", """{"approved":true}""", ConfirmationDecision.AllowOnce)]
    [InlineData("resolved", """{"approved":false}""", ConfirmationDecision.Deny)]
    [InlineData("resolved", """{"approved":"true"}""", ConfirmationDecision.Deny)]
    [InlineData("resolved", """{}""", ConfirmationDecision.Deny)]
    [InlineData("cancelled", """{"approved":true}""", ConfirmationDecision.Deny)]
    public void Only_a_clear_yes_allows_and_only_once(string status, string payload, ConfirmationDecision decision)
    {
        var question = new ApprovalQuestion("q", "Bash", null, null, new FolderRequest(FolderQuestion.UseFolder, "/a/b", "/a", true, null, null, true, null));

        var answer = AgUiRoutes.AnswerTo(question, new AGUIResume { InterruptId = "q", Status = status, Payload = JsonDocument.Parse(payload).RootElement });

        Assert.Equal(decision, answer.Decision);
        Assert.Equal(decision == ConfirmationDecision.AllowOnce ? FolderChoice.AllowForChat : FolderChoice.Decline, answer.Folder!.Choice);
    }

    [Fact]
    public async Task The_route_is_off_until_an_admin_turns_it_on_and_needs_a_token()
    {
        var settings = factory.Services.GetRequiredService<IWorkspaceSettingsStore>();
        var client = factory.CreateClient();

        using (var anonymous = await client.PostAsync(new Uri("/v1/ag-ui", UriKind.Relative), Json(Body)))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.TestAdminToken);
        await settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.AgUiEnabled, "false");
        using (var off = await client.PostAsync(new Uri("/v1/ag-ui", UriKind.Relative), Json(Body)))
            Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);

        await settings.SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.AgUiEnabled, "true");
        using (var on = await client.PostAsync(new Uri("/v1/ag-ui", UriKind.Relative), Json(Body)))
        {
            var text = await on.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, on.StatusCode);
            Assert.Contains("\"RUN_STARTED\"", text, StringComparison.Ordinal);
            Assert.Contains("\"RUN_FINISHED\"", text, StringComparison.Ordinal);
        }

        using (var stale = await client.PostAsync(new Uri("/v1/ag-ui", UriKind.Relative),
            Json("""{"threadId":"ag-1","runId":"r2","messages":[],"resume":[{"interruptId":"gone","status":"resolved"}]}""")))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    [Fact]
    public async Task Another_persons_thread_does_not_exist()
    {
        await factory.Services.GetRequiredService<IWorkspaceSettingsStore>()
            .SetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, WorkspaceSettingsKeys.AgUiEnabled, "true");
        factory.SessionStore.Seed("ag-theirs", "someone-else");
        var users = factory.Services.GetRequiredService<IUserService>();
        var member = await users.GetAsync("ag-member") ?? await users.CreateAsync(userId: "ag-member", role: "user");
        var token = await factory.Services.GetRequiredService<ITokenService>().IssueAsync(member.UserId, name: "test");
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Plaintext);

        using var response = await client.PostAsync(new Uri("/v1/ag-ui", UriKind.Relative), Json(Body.Replace("ag-1", "ag-theirs", StringComparison.Ordinal)));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");
}
