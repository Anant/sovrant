using System.Collections.Concurrent;
using Sovrant.Runtime.Folders;

namespace Sovrant.Tools.Worktree;

/// <summary>
/// Tracks the active git worktree. A conversation with a working folder has its own, like the shell's
/// current directory (<see cref="ShellSessionState"/>); without one there is a single one per process.
/// </summary>
public sealed class WorktreeState
{
    private readonly ConcurrentDictionary<(string SessionId, string Folder), Active> _byChat = new();

    /// <summary>A worktree in use, and where commands ran before it.</summary>
    public sealed record Active(string Path, string PreviousDirectory);

    /// <summary>The worktree in use by this conversation, or <see langword="null"/>.</summary>
    public Active? Current
    {
        get => _byChat.GetValueOrDefault(Key);
        set
        {
            if (value is null)
                _byChat.TryRemove(Key, out _);
            else
                _byChat[Key] = value;
        }
    }

    /// <summary>Where a command that keeps no directory of its own should start.</summary>
    public string? CommandDirectory =>
        Current is { } active && Directory.Exists(active.Path) ? active.Path : WorkingFolder.Current?.Path;

    private static (string, string) Key =>
        WorkingFolder.Current is { } working ? (working.SessionId, working.Path) : (string.Empty, string.Empty);
}
