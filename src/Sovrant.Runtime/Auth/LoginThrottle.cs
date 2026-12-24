using System.Collections.Concurrent;

namespace Sovrant.Runtime.Auth;

/// <summary>
/// Counts failed sign-ins per account. After <see cref="MaxFailures"/> within <see cref="Window"/>
/// further attempts are refused until the window ends. Kept in memory: a restart clears it.
/// </summary>
internal sealed class LoginThrottle(TimeProvider? time = null)
{
    internal const int MaxFailures = 10;
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Since)> _failures = new(StringComparer.Ordinal);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public bool IsLocked(string userId) =>
        _failures.TryGetValue(userId, out var f) && f.Count >= MaxFailures && _time.GetUtcNow() - f.Since < Window;

    public void RecordFailure(string userId)
    {
        var now = _time.GetUtcNow();
        _failures.AddOrUpdate(
            userId,
            _ => (1, now),
            (_, f) => now - f.Since < Window ? (f.Count + 1, f.Since) : (1, now));
    }

    public void Clear(string userId) => _failures.TryRemove(userId, out _);
}
