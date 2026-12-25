using System.Collections.Concurrent;
using Sovrant.Runtime.Folders;

namespace Sovrant.Tools;

/// <summary>
/// Phase 43 — tracks the logical current working directory for shell tools
/// (<see cref="Core.BashTool"/> in particular) so that <c>cd</c> issued in
/// one invocation persists into the next. Without this, every BashTool call
/// spawned a fresh process inheriting Sovrant's launch cwd, and <c>cd /foo</c>
/// died with the child.
///
/// A conversation with a working folder (Phase 165) keeps its own place, starting
/// there. Without one there is a single shell per process, which matches how a
/// human runs a terminal.
///
/// Thread-safe: the getter/setter are guarded by a simple lock because tool
/// executions on the same conversation are sequential but nothing in the
/// type system enforces that.
/// </summary>
public sealed class ShellSessionState
{
    private readonly object _gate = new();
    private string _currentDirectory;
    private readonly ConcurrentDictionary<(string SessionId, string Folder), string> _byChat = new();

    public ShellSessionState()
    {
        _currentDirectory = Directory.GetCurrentDirectory();
    }

    /// <summary>
    /// The logical cwd for shell tools. Initialized to the process cwd at
    /// construction; updated by BashTool after each command runs.
    /// </summary>
    public string CurrentDirectory
    {
        get
        {
            if (WorkingFolder.Current is { } working)
                return _byChat.GetOrAdd((working.SessionId, working.Path), working.Path);
            lock (_gate) return _currentDirectory;
        }
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            if (WorkingFolder.Current is { } working)
                _byChat[(working.SessionId, working.Path)] = value;
            else
                lock (_gate) _currentDirectory = value;
        }
    }
}
