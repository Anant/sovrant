namespace Sovrant.Runtime.Library;

/// <summary>
/// The chat the current reply reads the Library for. An agent, team or swarm started during the reply reads as that chat,
/// so it sees exactly what the chat may.
/// </summary>
public static class LibraryReply
{
    private static readonly AsyncLocal<LibraryChat?> CurrentValue = new();

    public static LibraryChat? Current => CurrentValue.Value;

    public static IDisposable Begin(LibraryChat? chat)
    {
        var previous = CurrentValue.Value;
        CurrentValue.Value = chat;
        return new Restore(previous);
    }

    private sealed class Restore(LibraryChat? previous) : IDisposable
    {
        public void Dispose() => CurrentValue.Value = previous;
    }
}
