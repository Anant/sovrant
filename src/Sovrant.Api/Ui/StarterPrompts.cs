namespace Sovrant.Api.Ui;

/// <summary>
/// One starter card on the new-chat welcome. It either sends <paramref name="Text"/> to the chat, or, when chat has no tool
/// that can finish the job, opens the screen that can.
/// </summary>
/// <param name="Icon">The card's icon (see <see cref="IconNames"/>).</param>
/// <param name="Text">What the card says; also the message it sends when it opens no screen.</param>
/// <param name="WebHref">The Web page it opens, or null when it sends the message.</param>
/// <param name="DesktopPage">The Desktop page it opens, or null when it sends the message.</param>
public sealed record StarterPrompt(string Icon, string Text, string? WebHref = null, string? DesktopPage = null);

/// <summary>
/// Phase 159: the starter cards on the new-chat welcome. They are hidden, on Web and Desktop, until the ones that go to a
/// model have been shown to work with real models; set <see cref="Enabled"/> to <c>true</c> to bring them back. The "What
/// Sovrant can do" cards are links, not prompts, and are not affected.
/// </summary>
public static class StarterPrompts
{
    /// <summary>Asks the chat for a team and a report from it.</summary>
    public const string Team = "Create a team that researches a topic and produces a structured report";

    /// <summary>Asks the chat to run a swarm.</summary>
    public const string Swarm = "Build a best-practice swarm that parallelizes tasks across agents";

    /// <summary>Asks the chat for a workflow.</summary>
    public const string Workflow = "Set up a workflow that reviews a project and writes a status update";

    /// <summary>Whether the starter cards are shown.</summary>
    public static bool Enabled => false;

    /// <summary>The welcome sentence under "What are you working on?", matching whether the starter cards are shown.</summary>
    public static string WelcomeLine => Enabled
        ? "Chat with any model, or put agents, teams and workflows to work. Pick a starting point, or just type below."
        : "Chat with any model, or put agents, teams and workflows to work. Just type below.";

    /// <summary>
    /// The cards that can succeed for this person: only admins can create agents and connect MCP servers, and a swarm that is
    /// switched off opens Orchestration, where it is switched on.
    /// </summary>
    public static IReadOnlyList<StarterPrompt> For(bool isAdmin, bool swarmEnabled)
    {
        List<StarterPrompt> cards =
        [
            new(IconNames.Team, Team),
            swarmEnabled ? new(IconNames.Swarm, Swarm) : new(IconNames.Swarm, "Turn on agent swarms", "/orchestration", "Orchestration"),
            new(IconNames.Workflow, Workflow),
            new(IconNames.Orchestration, "Set up a pipeline of agents for code review and testing", "/orchestration", "Orchestration"),
        ];
        if (isAdmin)
        {
            cards.Insert(0, new(IconNames.Agents, "Create a custom agent", "/agents?new=1", "Agents"));
            cards.Add(new(IconNames.Integrations, "Connect an MCP server", "/admin/integrations", "AdminPlatformIntegrations"));
        }
        return cards;
    }
}
