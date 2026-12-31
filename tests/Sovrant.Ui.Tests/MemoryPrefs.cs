using System.Collections.Concurrent;
using Sovrant.Runtime.Preferences;

namespace Sovrant.Ui.Tests;

/// <summary>A person's preferences, kept in memory.</summary>
internal sealed class MemoryPrefs : IUserPreferenceStore
{
    private readonly ConcurrentDictionary<(string, string), string> _values = new();

    public Task<string?> GetAsync(string userId, string key, CancellationToken ct = default) =>
        Task.FromResult(_values.TryGetValue((userId, key), out var v) ? v : null);

    public Task SetAsync(string userId, string key, string value, CancellationToken ct = default)
    {
        _values[(userId, key)] = value;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string userId, string key, CancellationToken ct = default)
    {
        _values.TryRemove((userId, key), out _);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<string, string>> GetAllAsync(string userId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(_values.Where(kv => kv.Key.Item1 == userId)
            .ToDictionary(kv => kv.Key.Item2, kv => kv.Value));
}
