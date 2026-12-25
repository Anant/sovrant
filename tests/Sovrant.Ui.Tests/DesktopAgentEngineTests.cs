using System.Collections.Concurrent;
using Sovrant.Desktop.ViewModels;
using Sovrant.Runtime.Conversation.Engines;
using Sovrant.Runtime.Workspaces;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Phase 164: an admin picks the engine for new chats in Governance.</summary>
public sealed class DesktopAgentEngineTests
{
    private sealed class MemorySettings : IWorkspaceSettingsStore
    {
        public ConcurrentDictionary<string, string> Data { get; } = new(StringComparer.Ordinal);
        public Task<string?> GetGlobalAsync(string key, CancellationToken ct = default) => GetAsync(WorkspaceSettingsKeys.GlobalWorkspaceId, key, ct);
        public Task<string?> GetAsync(string workspaceId, string key, CancellationToken ct = default) => Task.FromResult(Data.GetValueOrDefault(workspaceId + "/" + key));
        public Task SetAsync(string workspaceId, string key, string value, CancellationToken ct = default) { Data[workspaceId + "/" + key] = value; return Task.CompletedTask; }
        public Task DeleteAsync(string workspaceId, string key, CancellationToken ct = default) { Data.TryRemove(workspaceId + "/" + key, out _); return Task.CompletedTask; }
        public Task<IReadOnlyDictionary<string, string>> GetAllAsync(string workspaceId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(Data, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Sovrants_Own_Engine_Is_The_Default_And_A_Choice_Is_Saved_And_Shown_Again()
    {
        var store = new MemorySettings();
        var screen = new GovernanceViewModel(store);
        Assert.True(screen.IsOwnEngine);

        await screen.ChooseEngineCommand.ExecuteAsync(AgentEngines.Microsoft);

        Assert.False(screen.IsOwnEngine);
        Assert.Equal(AgentEngines.Microsoft, await store.GetGlobalAsync(WorkspaceSettingsKeys.AgentEngine, TestContext.Current.CancellationToken));
        Assert.True(new GovernanceViewModel(store).IsMicrosoftEngine);
    }

    [Fact]
    public void A_Message_That_Was_Never_Sent_Has_No_Line_Under_It()
    {
        var message = new MessageViewModel { Role = "assistant", IsComplete = true };
        Assert.True(message.HasMetaLine);

        message.EngineFailed = true;

        Assert.False(message.HasMetaLine);
    }
}
