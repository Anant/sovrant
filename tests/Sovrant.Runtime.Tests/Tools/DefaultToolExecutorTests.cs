using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Api.Types;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Tools;

namespace Sovrant.Runtime.Tests.Tools;

/// <summary>Tests for <see cref="DefaultToolExecutor"/>.</summary>
public sealed class DefaultToolExecutorTests
{
    private static JsonElement EmptyInput => JsonDocument.Parse("{}").RootElement;

    private static ToolDefinition MakeDefinition(string name) =>
        new(name, EmptyInput);

    private static DefaultToolExecutor CreateExecutor(
        PermissionMode mode,
        IToolRegistry? registry = null)
    {
        var policy = new ModeAwarePermissionPolicy(mode);
        registry ??= new InMemoryToolRegistry();
        return new DefaultToolExecutor(registry, policy, new NullGovernanceMonitor(), new DenyAllConfirmationHandler(), NullLogger<DefaultToolExecutor>.Instance);
    }

    [Fact]
    public async Task ExecuteAsync_AllowedTool_ReturnsSuccess()
    {
        var registry = new InMemoryToolRegistry();
        registry.Register(MakeDefinition("safe_tool"), (_, _) => Task.FromResult("done"));

        var executor = CreateExecutor(PermissionMode.DontAsk, registry);
        var result = await executor.ExecuteAsync("safe_tool", EmptyInput);

        Assert.True(result.Success);
        Assert.Equal("done", result.Output);
        Assert.False(result.IsError);
    }

    [Fact]
    public async Task ExecuteAsync_UnknownTool_ReturnsError()
    {
        var executor = CreateExecutor(PermissionMode.DontAsk);
        var result = await executor.ExecuteAsync("unknown_tool", EmptyInput);

        Assert.False(result.Success);
        Assert.True(result.IsError);
        Assert.Contains("Unknown tool", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_PlanMode_DeniesDestructiveTool()
    {
        var executor = CreateExecutor(PermissionMode.Plan);
        var result = await executor.ExecuteAsync("bash", EmptyInput);

        Assert.False(result.Success);
        Assert.True(result.IsError);
        Assert.Contains("blocked", result.Output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_DefaultMode_RequiresConfirmationForBash()
    {
        var executor = CreateExecutor(PermissionMode.Default);
        var result = await executor.ExecuteAsync("bash", EmptyInput);

        Assert.False(result.Success);
        Assert.True(result.IsError);
        Assert.Contains("denied", result.Output, StringComparison.OrdinalIgnoreCase);
    }

    // --- "Ask each time" command rules (Phase 161) ---

    private sealed class AskMonitor : IGovernanceMonitor
    {
        public Task<GovernanceVerdict> EvaluateAsync(GovernanceContext context, CancellationToken ct = default) =>
            Task.FromResult(context.Phase == GovernancePhase.Pre
                ? new GovernanceVerdict(GovernanceAction.Ask, "npm publish asks each time", "CommandRule")
                : GovernanceVerdict.Allowed);
    }

    private sealed class BlockMonitor : IGovernanceMonitor
    {
        public Task<GovernanceVerdict> EvaluateAsync(GovernanceContext context, CancellationToken ct = default) =>
            Task.FromResult(new GovernanceVerdict(GovernanceAction.Block, "dangerous", "DangerousCommand"));
    }

    [Fact]
    public async Task ABlockedCommand_IsRefusedWithoutAskingForApproval()
    {
        var handler = new CountingHandler(ConfirmationDecision.AllowOnce);
        var executor = new DefaultToolExecutor(new InMemoryToolRegistry(), new ModeAwarePermissionPolicy(PermissionMode.Default),
            new BlockMonitor(), handler, NullLogger<DefaultToolExecutor>.Instance);

        var result = await executor.ExecuteAsync("Bash", EmptyInput);

        Assert.Contains("Blocked by governance", result.Output, StringComparison.Ordinal);
        Assert.Equal(0, handler.Asked);
    }

    private sealed class CountingHandler(ConfirmationDecision decision) : IToolConfirmationHandler
    {
        public int Asked { get; private set; }

        public Task<ConfirmationDecision> RequestConfirmationAsync(string toolName, JsonElement input, CancellationToken ct)
        {
            Asked++;
            return Task.FromResult(decision);
        }
    }

    private static DefaultToolExecutor CreateAskingExecutor(PermissionMode mode, CountingHandler handler, IPerTurnApprovalCache? cache = null)
    {
        var registry = new InMemoryToolRegistry();
        registry.Register(MakeDefinition("Bash"), (_, _) => Task.FromResult("done"));
        return new DefaultToolExecutor(registry, new ModeAwarePermissionPolicy(mode), new AskMonitor(), handler,
            NullLogger<DefaultToolExecutor>.Instance, cache);
    }

    [Fact]
    public async Task AskRule_AsksEveryTime_EvenWhenPermissionsAreBypassed()
    {
        var handler = new CountingHandler(ConfirmationDecision.AllowForTurn);
        var executor = CreateAskingExecutor(PermissionMode.BypassPermissions, handler, new PerTurnApprovalCache());

        Assert.True((await executor.ExecuteAsync("Bash", EmptyInput)).Success);
        Assert.True((await executor.ExecuteAsync("Bash", EmptyInput)).Success);

        Assert.Equal(2, handler.Asked);
    }

    [Fact]
    public async Task AskRule_DoesNotAskTwiceForOneCall()
    {
        var handler = new CountingHandler(ConfirmationDecision.AllowOnce);

        Assert.True((await CreateAskingExecutor(PermissionMode.Default, handler).ExecuteAsync("Bash", EmptyInput)).Success);

        Assert.Equal(1, handler.Asked);
    }

    [Fact]
    public async Task AskRule_Declined_DoesNotRunAndSaysWhy()
    {
        var executor = CreateAskingExecutor(PermissionMode.BypassPermissions, new CountingHandler(ConfirmationDecision.Deny));

        var result = await executor.ExecuteAsync("Bash", EmptyInput);

        Assert.True(result.IsError);
        Assert.Contains("npm publish asks each time", result.Output, StringComparison.Ordinal);
    }
}
