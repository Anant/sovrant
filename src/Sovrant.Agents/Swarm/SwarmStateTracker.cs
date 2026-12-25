using System.Collections.Concurrent;

namespace Sovrant.Agents.Swarm;

/// <summary>Tracks live and completed swarm results for status queries.</summary>
public sealed class SwarmStateTracker : ISwarmStateTracker
{
    /// <summary>How many swarms are remembered; the ones not updated for longest are dropped first.</summary>
    internal const int Capacity = 200;

    private readonly ConcurrentDictionary<string, (SwarmResult Result, long Updated)> _swarms = new(StringComparer.Ordinal);
    private long _updates;

    /// <summary>Updates or inserts the swarm result.</summary>
    public void Update(string swarmId, SwarmResult result)
    {
        _swarms[swarmId] = (result, Interlocked.Increment(ref _updates));
        if (_swarms.Count <= Capacity) return;
        foreach (var (id, _) in _swarms.OrderBy(s => s.Value.Updated).Take(_swarms.Count - Capacity))
            _swarms.TryRemove(id, out _);
    }

    /// <summary>Returns the result for a given swarm, or <c>null</c> if not found.</summary>
    public SwarmResult? Get(string swarmId) =>
        _swarms.TryGetValue(swarmId, out var swarm) ? swarm.Result : null;

    /// <summary>Returns the most recently updated swarm result, or <c>null</c> if none.</summary>
    public SwarmResult? GetLatest() =>
        _swarms.IsEmpty ? null : _swarms.Values.MaxBy(s => s.Updated).Result;

    /// <summary>Returns all tracked swarm IDs.</summary>
    public IReadOnlyList<string> ListIds() => [.. _swarms.Keys];
}
