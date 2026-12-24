using Sovrant.Runtime.Permissions;

namespace Sovrant.Runtime.Tests.Permissions;

/// <summary>Tests for <see cref="ModeAwarePermissionPolicy"/>.</summary>
public sealed class ModeAwarePermissionPolicyTests
{
    [Fact]
    public void Evaluate_BypassPermissions_AllowsDestructiveTools()
    {
        var policy = new ModeAwarePermissionPolicy(PermissionMode.BypassPermissions);
        Assert.Equal(PolicyDecision.Allow, policy.Evaluate("bash", isDestructive: true));
    }

    /// <summary>
    /// Phase 59 hardened DontAsk: Dangerous-tier tools now require confirmation
    /// unless SOVRANT_UNSAFE_DONTASK=true is set (for CI pipelines only).
    /// </summary>
    [Fact]
    public void Evaluate_DontAsk_RequiresConfirmationForDangerousTools()
    {
        var policy = new ModeAwarePermissionPolicy(PermissionMode.DontAsk);
        Assert.Equal(PolicyDecision.RequireConfirmation, policy.Evaluate("bash", isDestructive: true));
    }

    [Fact]
    public void Evaluate_DontAsk_AllowsSafeAndModerateTools()
    {
        var policy = new ModeAwarePermissionPolicy(PermissionMode.DontAsk);
        Assert.Equal(PolicyDecision.Allow, policy.Evaluate("read", isDestructive: false));
        Assert.Equal(PolicyDecision.Allow, policy.Evaluate("write", isDestructive: true));
    }

    [Fact]
    public void Evaluate_PlanMode_DeniesDestructiveTools()
    {
        var policy = new ModeAwarePermissionPolicy(PermissionMode.Plan);
        Assert.Equal(PolicyDecision.Deny, policy.Evaluate("write_file", isDestructive: true));
    }

    [Fact]
    public void Evaluate_PlanMode_AllowsReadTools()
    {
        var policy = new ModeAwarePermissionPolicy(PermissionMode.Plan);
        Assert.Equal(PolicyDecision.Allow, policy.Evaluate("Read", isDestructive: false));
    }

    [Fact]
    public void Evaluate_AcceptEdits_AllowsFileEditTools()
    {
        var policy = new ModeAwarePermissionPolicy(PermissionMode.AcceptEdits);
        Assert.Equal(PolicyDecision.Allow, policy.Evaluate("write_file", isDestructive: true));
    }

    [Fact]
    public void Evaluate_AcceptEdits_RequiresConfirmationForBash()
    {
        var policy = new ModeAwarePermissionPolicy(PermissionMode.AcceptEdits);
        Assert.Equal(PolicyDecision.RequireConfirmation, policy.Evaluate("bash", isDestructive: true));
    }

    [Fact]
    public void Evaluate_Default_RequiresConfirmationForDestructiveTool()
    {
        var policy = new ModeAwarePermissionPolicy(PermissionMode.Default);
        Assert.Equal(PolicyDecision.RequireConfirmation, policy.Evaluate("bash", isDestructive: true));
    }

    [Fact]
    public void Evaluate_Default_AllowsNonDestructiveTool()
    {
        var policy = new ModeAwarePermissionPolicy(PermissionMode.Default);
        Assert.Equal(PolicyDecision.Allow, policy.Evaluate("Read", isDestructive: false));
    }

    [Theory]
    [InlineData("Bash")]
    [InlineData("PowerShell")]
    [InlineData("REPL")]
    [InlineData("TaskCreate")]
    public void EveryToolThatRunsCommands_AsksInDefaultMode_AndIsRefusedInPlanMode(string tool)
    {
        var isDestructive = ModeAwarePermissionPolicy.IsDestructive(tool);

        Assert.Equal(PolicyDecision.RequireConfirmation, new ModeAwarePermissionPolicy(PermissionMode.Default).Evaluate(tool, isDestructive));
        Assert.Equal(PolicyDecision.RequireConfirmation, new ModeAwarePermissionPolicy(PermissionMode.AcceptEdits).Evaluate(tool, isDestructive));
        Assert.Equal(PolicyDecision.Deny, new ModeAwarePermissionPolicy(PermissionMode.Plan).Evaluate(tool, isDestructive));
    }

    [Theory]
    [InlineData("bash", true)]
    [InlineData("write_file", true)]
    [InlineData("edit_file", true)]
    [InlineData("read_file", false)]
    [InlineData("list_directory", false)]
    public void IsDestructive_ReturnsExpected(string tool, bool expected)
    {
        Assert.Equal(expected, ModeAwarePermissionPolicy.IsDestructive(tool));
    }
}

public sealed class ModeAwarePermissionPolicyChangingToolTests
{
    [Theory]
    [InlineData("NotebookEdit")]
    [InlineData("LspRename")]
    [InlineData("EnterWorktree")]
    [InlineData("Verify")]
    [InlineData("MCPTool")]
    [InlineData("some_mcp_server_tool")]
    [InlineData("Agent")]
    [InlineData("Workflow")]
    public void ChangingTool_AsksInDefaultMode_AndIsRefusedInPlanMode(string tool)
    {
        var destructive = ModeAwarePermissionPolicy.IsDestructive(tool);

        Assert.Equal(PolicyDecision.RequireConfirmation, new ModeAwarePermissionPolicy(PermissionMode.Default).Evaluate(tool, destructive));
        Assert.Equal(PolicyDecision.Deny, new ModeAwarePermissionPolicy(PermissionMode.Plan).Evaluate(tool, destructive));
    }

    [Theory]
    [InlineData("Read")]
    [InlineData("ExitPlanMode")]
    [InlineData("TodoWrite")]
    public void ToolThatChangesNothing_IsAllowed(string tool)
    {
        Assert.Equal(PolicyDecision.Allow, new ModeAwarePermissionPolicy(PermissionMode.Default).Evaluate(tool, false));
        Assert.Equal(PolicyDecision.Allow, new ModeAwarePermissionPolicy(PermissionMode.Plan).Evaluate(tool, false));
    }
}

public sealed class ModeAwarePermissionPolicyVerifyTests
{
    [Theory]
    [InlineData(PermissionMode.Default, PolicyDecision.RequireConfirmation)]
    [InlineData(PermissionMode.AcceptEdits, PolicyDecision.RequireConfirmation)]
    [InlineData(PermissionMode.DontAsk, PolicyDecision.RequireConfirmation)]
    [InlineData(PermissionMode.Plan, PolicyDecision.Deny)]
    public void Verify_IsTreatedLikeAShellCommand(PermissionMode mode, PolicyDecision expected)
    {
        var policy = new ModeAwarePermissionPolicy(mode);

        Assert.Equal(expected, policy.Evaluate("Verify", ModeAwarePermissionPolicy.IsDestructive("Verify")));
    }
}
