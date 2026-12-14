namespace Sovrant.Api.Ui;

/// <summary>
/// Phase 159: the six "starter" cards on the new-chat welcome (create an agent, build a team, design a swarm, set up a
/// workflow, orchestrate a pipeline, connect an MCP server) are plain prompts sent to whatever model is selected. They are
/// hidden, on Web and Desktop, until each one has been shown to work. The cards and their wording stay in the code; set this
/// to <c>true</c> to bring them back. The "What Sovrant can do" cards are links, not prompts, and are not affected.
/// </summary>
public static class StarterPrompts
{
    /// <summary>Whether the starter cards are shown.</summary>
    public static bool Enabled => false;

    /// <summary>The welcome sentence under "What are you working on?", matching whether the starter cards are shown.</summary>
    public static string WelcomeLine => Enabled
        ? "Chat with any model, or put agents, teams and workflows to work. Pick a starting point, or just type below."
        : "Chat with any model, or put agents, teams and workflows to work. Just type below.";
}
