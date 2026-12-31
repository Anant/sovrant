using System.Collections.Concurrent;
using Sovrant.Desktop.ViewModels;
using Sovrant.Runtime.Workspaces;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Desktop Governance can change the governance level (it was display-only; Web could). Every change saves at once.</summary>
public sealed class DesktopGovernanceLevelTests
{
    private sealed class MemorySettings : IWorkspaceSettingsStore
    {
        public ConcurrentDictionary<string, string> Data { get; } = new(StringComparer.Ordinal);
        public Task<string?> GetGlobalAsync(string key, CancellationToken ct = default) => Task.FromResult(Data.TryGetValue(key, out var v) ? v : null);
        public Task<string?> GetAsync(string workspaceId, string key, CancellationToken ct = default) => GetGlobalAsync(key, ct);
        public Task SetAsync(string workspaceId, string key, string value, CancellationToken ct = default) { Data[key] = value; return Task.CompletedTask; }
        public Task DeleteAsync(string workspaceId, string key, CancellationToken ct = default) { Data.TryRemove(key, out _); return Task.CompletedTask; }
        public Task<IReadOnlyDictionary<string, string>> GetAllAsync(string workspaceId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(Data, StringComparer.Ordinal));
    }

    private static async Task<string?> WaitForAsync(MemorySettings store, string key, string expected)
    {
        for (var i = 0; i < 60; i++)
        {
            if (store.Data.TryGetValue(key, out var v) && v == expected) return v;
            await Task.Delay(50);
        }
        return store.Data.GetValueOrDefault(key);
    }

    [Fact]
    public void LevelOptions_MatchWeb_AndStartOnStandard()
    {
        var vm = new GovernanceViewModel(new MemorySettings());
        Assert.Equal(new[] { "Minimal", "Standard", "Strict" }, vm.LevelOptions);
        Assert.Equal("Standard", vm.SelectedLevel);
    }

    [Fact]
    public async Task PickingALevel_SavesItAtOnce()
    {
        var store = new MemorySettings();
        var vm = new GovernanceViewModel(store);

        vm.SelectedLevel = "Strict";

        Assert.Equal("Strict", await WaitForAsync(store, WorkspaceSettingsKeys.GovernanceLevel, "Strict"));
        Assert.Equal("Strict", vm.GovernanceLevel, ignoreCase: true);
    }

    [Fact]
    public async Task ASavedLevel_IsShownWhenTheScreenOpens()
    {
        var store = new MemorySettings();
        store.Data[WorkspaceSettingsKeys.GovernanceLevel] = "minimal";

        var vm = new GovernanceViewModel(store);

        Assert.Equal("Minimal", vm.SelectedLevel);
        await Task.Delay(100);
        Assert.Equal("minimal", store.Data[WorkspaceSettingsKeys.GovernanceLevel]); // opening the screen does not rewrite it
    }
}
