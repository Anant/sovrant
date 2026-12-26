namespace Sovrant.Runtime.ChatFiles;

/// <summary>
/// The files that go with the message about to be run. A host sets it around
/// <see cref="Conversation.IConversationRuntime.RunTurnAsync"/>.
/// </summary>
public static class TurnFiles
{
    private static readonly AsyncLocal<IReadOnlyList<string>?> s_current = new();

    /// <summary>The ids of the files, or none.</summary>
    public static IReadOnlyList<string> Current => s_current.Value ?? [];

    /// <summary>Sends these files with the next message, until disposed.</summary>
    public static IDisposable Begin(IReadOnlyList<string>? fileIds)
    {
        var previous = s_current.Value;
        s_current.Value = fileIds;
        return new Restorer(() => s_current.Value = previous);
    }
}

internal sealed class Restorer(Action restore) : IDisposable
{
    public void Dispose() => restore();
}
