using System.Text.Json.Nodes;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Agents.Swarm;
using Sovrant.Agents.Teams;
using Sovrant.Api.Ui;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workflows;
using Sovrant.Web.Adapters;

namespace Sovrant.Web.Tests;

/// <summary>
/// Phase 159 — each starter that goes to the chat, sent as the person would, to a scripted model over HTTP: the right tool
/// is offered and called, and what it makes is where the person looks for it.
/// </summary>
[Collection(WebCollection.Name)]
public sealed class StarterPromptTests(WebFixture web)
{
    [Fact]
    public async Task Team_ExistsInOrchestration_AndItsRunIsThePersons()
    {
        const string sam = "sam.team@example.com";
        var chat = await SendAsync(sam, StarterPrompts.Team, results => results.Count switch
        {
            0 =>
            [
                Call("TeamCreate", new { name = "researcher", team_name = "Tea team", prompt = "Find the facts." }),
                Call("TeamCreate", new { name = "writer", team_name = "Tea team", prompt = "Write the report." }),
            ],
            2 => [Call("TeamRun", new { team_id = JsonDocument.Parse(results[0]).RootElement.GetProperty("team_id").GetString(), task = "Report on tea" })],
            _ => [],
        });

        var teams = web.Services.GetRequiredService<ITeamRegistry>();
        var team = Assert.Single(teams.ListTeams(), t => t.Name == "Tea team");
        Assert.Equal(sam, team.CreatedBy);
        Assert.Equal(2, teams.GetTeamMembers(team.Id).Count);
        Assert.Contains(ScriptedModel.AgentAnswer, chat.LastResult, StringComparison.Ordinal);
        Assert.Contains(await RunsAsync(sam), r => r.TeamId == team.Id && r.Status == "succeeded" && r.SessionId == chat.SessionId);
    }

    [Fact]
    public async Task Swarm_TurnedOnInOrchestration_RunsAtOnce_AndShowsInActivity()
    {
        const string sam = "sam.swarm@example.com";
        var saved = web.Services.GetRequiredService<ISwarmConfigStore>();
        static JsonObject[] Script(IReadOnlyList<string> results) =>
            results.Count == 0 ? [Call("Swarm", new { prompt = "Compare tea and coffee" })] : [];

        Assert.Contains("Turn it on in Orchestration", (await SendAsync(sam, StarterPrompts.Swarm, Script)).LastResult, StringComparison.Ordinal);

        await saved.SetAsync(string.Empty, new SwarmConfig { Enabled = true, QualityGateEnabled = false });
        try
        {
            var chat = await SendAsync(sam, StarterPrompts.Swarm, Script);

            Assert.Contains(ScriptedModel.AgentAnswer, chat.LastResult, StringComparison.Ordinal);
            Assert.Contains(await RunsAsync(sam), r => r.Kind == "swarm" && r.Status == "succeeded" && r.SessionId == chat.SessionId);
        }
        finally { await saved.SetAsync(string.Empty, new SwarmConfig()); }
    }

    [Fact]
    public async Task Workflow_BelongsToThePersonWhoAsked()
    {
        const string sam = "sam.flow@example.com", priya = "priya.flow@example.com";
        await SendAsync(sam, StarterPrompts.Workflow, results => results.Count == 0
            ? [Call("Workflow", new { action = "create", goal = "Review the tea project", owner_user_id = priya })]
            : []);

        var store = web.Services.GetRequiredService<IWorkflowStore>();
        var workflow = Assert.Single(await store.ListAsync(sam, null, 10));
        Assert.Equal("Review the tea project", workflow.Goal);
        Assert.Empty(await store.ListAsync(priya, null, 10));

        var chat = await SendAsync(priya, StarterPrompts.Workflow, results => results.Count == 0
            ? [Call("Workflow", new { action = "get", workflow_id = workflow.Id })]
            : []);
        Assert.Contains("not found", chat.LastResult, StringComparison.Ordinal);
    }

    [Fact]
    public void Cards_ThatChatCannotFinish_OpenAScreen_AndAdminOnesAreForAdmins()
    {
        var member = StarterPrompts.For(isAdmin: false, swarmEnabled: false);

        Assert.Equal([StarterPrompts.Team, "Turn on agent swarms", StarterPrompts.Workflow], member.Take(3).Select(c => c.Text));
        Assert.Equal(["/orchestration", "/orchestration"], member.Select(c => c.WebHref).OfType<string>());
        var admin = StarterPrompts.For(isAdmin: true, swarmEnabled: true);
        Assert.Equal(["/agents?new=1", "/orchestration", "/admin/integrations"], admin.Select(c => c.WebHref).OfType<string>());
        Assert.Contains(admin, c => c.Text == StarterPrompts.Swarm && c.WebHref is null);
    }

    private static JsonObject Call(string tool, object input) =>
        new() { ["name"] = tool, ["arguments"] = JsonSerializer.Serialize(input) };

    private Task<IReadOnlyList<AgentRunRecord>> RunsAsync(string person) =>
        web.Services.GetRequiredService<IAgentRunStore>().ListAsync(new AgentRunFilter(UserId: person));

    /// <summary>Sends <paramref name="starter"/> in a new chat of <paramref name="person"/>, allowing each tool once.</summary>
    private async Task<(string SessionId, string LastResult)> SendAsync(
        string person, string starter, Func<IReadOnlyList<string>, JsonObject[]> script)
    {
        await web.EnsureUserAsync(person);
        await using var model = new ScriptedModel(web.Services.GetRequiredService<MutableAuthProvider>(),
            web.Services.GetRequiredService<Sovrant.Runtime.Config.SovrantConfig>(), starter, script);
        var id = Guid.NewGuid().ToString("N");
        using var approvals = web.Services.GetRequiredService<BlazorConfirmationHandler>().Subscribe(person, () => id, r => r.Approve());
        var chat = await web.Services.GetRequiredService<IRuntimeSessionPool>().GetOrCreateAsync(id, ownerUserId: person);
        var last = string.Empty;
        using var _ = SessionContext.Push(chat.Config);
        await foreach (var e in chat.Runtime.RunTurnAsync(starter))
        {
            if (e is RuntimeEvent.RuntimeError error) Assert.Fail(error.Message);
            if (e is RuntimeEvent.ToolResult result) last = result.Content;
        }
        Assert.NotEmpty(last);
        return (id, last);
    }
}
