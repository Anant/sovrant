using System.Collections.Concurrent;
using Sovrant.Runtime.Conversation;

namespace Sovrant.Agents.Swarm;

/// <summary>Tracks live and completed swarm results for status queries.</summary>
public sealed class SwarmStateTracker : ISwarmStateTracker
{
    /// <summary>How many swarms are remembered; the ones not updated for longest are dropped first.</summary>
    internal const int Capacity = 200;

    private readonly ConcurrentDictionary<string, (SwarmResult Result, long Updated, string? Owner)> _swarms = new(StringComparer.Ordinal);
    private long _updates;

    /// <summary>Updates or inserts the swarm result.</summary>
    public void Update(string swarmId, SwarmResult result)
    {
        var updated = Interlocked.Increment(ref _updates);
        _swarms.AddOrUpdate(
            swarmId,
            _ => (result, updated, ChatOwner.Named),
            (_, known) => (result, updated, known.Owner ?? ChatOwner.Named));
        if (_swarms.Count <= Capacity) return;
        foreach (var (id, _) in _swarms.OrderBy(s => s.Value.Updated).Take(_swarms.Count - Capacity))
            _swarms.TryRemove(id, out _);
    }

    /// <summary>Returns the result for a given swarm, or <c>null</c> if not found.</summary>
    public SwarmResult? Get(string swarmId) =>
        _swarms.TryGetValue(swarmId, out var swarm) ? swarm.Result : null;

    /// <summary>
    /// Returns the most recently updated swarm result of the person the current work belongs to (of anyone when it
    /// names nobody), or <c>null</c> if none.
    /// </summary>
    public SwarmResult? GetLatest()
    {
        var user = ChatOwner.Named;
        return _swarms.Values
            .Where(s => user is null || string.Equals(s.Owner, user, StringComparison.Ordinal))
            .OrderByDescending(s => s.Updated)
            .Select(s => s.Result)
            .FirstOrDefault();
    }

    /// <summary>Who started a swarm, or <c>null</c> when nobody was named or it is not known.</summary>
    public string? OwnerOf(string swarmId) =>
        _swarms.TryGetValue(swarmId, out var swarm) ? swarm.Owner : null;

    /// <summary>Returns all tracked swarm IDs.</summary>
    public IReadOnlyList<string> ListIds() => [.. _swarms.Keys];
}
