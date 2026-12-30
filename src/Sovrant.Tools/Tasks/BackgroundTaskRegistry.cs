using System.Collections.Concurrent;
using Sovrant.Runtime.Conversation;

namespace Sovrant.Tools.Tasks;

/// <summary>
/// Tracks the background shell tasks. A server shares one of these, so each task keeps who started it and only
/// that person finds it. Work that names no person (the command line, Desktop without one) finds every task.
/// </summary>
public sealed class BackgroundTaskRegistry
{
    private readonly ConcurrentDictionary<string, BackgroundTaskInfo> _tasks = new(StringComparer.Ordinal);

    public BackgroundTaskInfo Add(BackgroundTaskInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        info.Owner ??= ChatOwner.Named;
        _tasks[info.Id] = info;
        return info;
    }

    public bool TryGet(string id, out BackgroundTaskInfo? info)
    {
        if (_tasks.TryGetValue(id, out info) && IsVisible(info))
            return true;
        info = null;
        return false;
    }

    public IReadOnlyList<BackgroundTaskInfo> All => [.. _tasks.Values.Where(IsVisible)];

    private static bool IsVisible(BackgroundTaskInfo info) =>
        ChatOwner.Named is not { } user || string.Equals(info.Owner, user, StringComparison.Ordinal);
}

/// <summary>Information about a background shell task.</summary>
public sealed class BackgroundTaskInfo
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public string Command { get; init; } = string.Empty;
    public string? Owner { get; set; }
    public string Description { get; set; } = string.Empty;
    public BackgroundTaskStatus Status { get; set; } = BackgroundTaskStatus.Running;
    public Processes.BoundedOutput OutputBuffer { get; } = new();
    public CancellationTokenSource Cts { get; } = new();
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    public int? ExitCode { get; set; }
}

/// <summary>The lifecycle status of a background task.</summary>
public enum BackgroundTaskStatus
{
    /// <summary>Task is currently running.</summary>
    Running,
    /// <summary>Task completed successfully (exit code 0).</summary>
    Completed,
    /// <summary>Task exited with a non-zero exit code.</summary>
    Failed,
    /// <summary>Task was cancelled.</summary>
    Cancelled,
}
