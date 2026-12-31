namespace Sovrant.Runtime.Conversation;

/// <summary>
/// Phase 150: what the model is told when the chat it answers in can show follow-up buttons.
/// <c>Sovrant.Rendering</c> reads exactly these names.
/// </summary>
public static class FollowUpPrompt
{
    /// <summary>A block as the model should write it.</summary>
    public const string Example =
        """
        root = FollowUps(["Which customers would pay more?", "Show it per customer", "Add December"])
        """;

    public const string Text =
        "\n\n## Follow-up suggestions\n" +
        "This chat can show buttons for what to ask next. Add them only when there are clear, useful next steps that " +
        "follow from your answer. Most replies need none, and never add them to greetings or short answers. To add them, " +
        "end your reply with their own fenced openui block:\n\n" +
        "```openui\n" + Example + "\n```\n\n" +
        "- At most 3, each under 60 characters, written as the person's next message would be.\n" +
        "- Only suggest what you can do.";
}
