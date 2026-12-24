using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Tests.Governance;

public sealed class GovernanceMonitorTests
{
    private static GovernanceMonitor CreateMonitor(GovernanceLevel level = GovernanceLevel.Strict)
    {
        var config = new GovernanceConfig
        {
            GovernanceLevelName = level.ToString(),
            AuditLog = false, // Disable file I/O in tests
        };
        return new GovernanceMonitor(LiveSettings.Static(config), NullAuditStore.Instance, NullLogger<GovernanceMonitor>.Instance);
    }

    // --- Pre-execution: Dangerous commands ---

    [Fact]
    public async Task Pre_DangerousCommand_Strict_Blocks()
    {
        var monitor = CreateMonitor(GovernanceLevel.Strict);
        var ctx = new GovernanceContext(GovernancePhase.Pre, "Bash", ToolInput: "rm -rf /");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Block, verdict.Action);
        Assert.Equal("DangerousCommand", verdict.Rule);
    }

    [Fact]
    public async Task Pre_DangerousCommand_Standard_Blocks()
    {
        var monitor = CreateMonitor(GovernanceLevel.Standard);
        var ctx = new GovernanceContext(GovernancePhase.Pre, "Bash", ToolInput: "rm -rf /");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Block, verdict.Action);
        Assert.Equal("DangerousCommand", verdict.Rule);
    }

    [Fact]
    public async Task Pre_DangerousCommand_Minimal_Allows()
    {
        var monitor = CreateMonitor(GovernanceLevel.Minimal);
        var ctx = new GovernanceContext(GovernancePhase.Pre, "Bash", ToolInput: "rm -rf /");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Allow, verdict.Action);
    }

    [Theory]
    [InlineData("""{"command":"grep -rn shutdown src"}""")]
    [InlineData("""{"command":"rm -rf ./build"}""")]
    [InlineData("""{"command":"ls","description":"before the reboot"}""")]
    public async Task Pre_DangerousTextThatIsNotRun_WarnsAtStandardAndBlocksAtStrict(string input)
    {
        var ctx = new GovernanceContext(GovernancePhase.Pre, "Bash", ToolInput: input);

        Assert.Equal(GovernanceAction.Warn, (await CreateMonitor(GovernanceLevel.Standard).EvaluateAsync(ctx)).Action);
        Assert.Equal(GovernanceAction.Block, (await CreateMonitor(GovernanceLevel.Strict).EvaluateAsync(ctx)).Action);
    }

    [Theory]
    [InlineData(GovernanceLevel.Minimal, GovernanceAction.Allow, GovernanceAction.Allow)]
    [InlineData(GovernanceLevel.Standard, GovernanceAction.Ask, GovernanceAction.Block)]
    [InlineData(GovernanceLevel.Strict, GovernanceAction.Ask, GovernanceAction.Block)]
    public async Task Pre_AdminRules_ApplyAboveMinimal_AndTellTheAgentWhy(GovernanceLevel level, GovernanceAction ask, GovernanceAction deny)
    {
        var config = new GovernanceConfig { GovernanceLevelName = level.ToString(), AuditLog = false };
        config.CommandRules.Add(new CommandRule("npm", "publish", Action: CommandRuleAction.Ask));
        config.CommandRules.Add(new CommandRule("terraform", "destroy", Message: "Ask the platform team."));
        using var monitor = new GovernanceMonitor(LiveSettings.Static(config), NullAuditStore.Instance, NullLogger<GovernanceMonitor>.Instance);

        var asked = await monitor.EvaluateAsync(new GovernanceContext(GovernancePhase.Pre, "Bash", ToolInput: """{"command":"npm publish"}"""));
        var denied = await monitor.EvaluateAsync(new GovernanceContext(GovernancePhase.Pre, "Bash", ToolInput: """{"command":"terraform destroy"}"""));

        Assert.Equal(ask, asked.Action);
        Assert.Equal(deny, denied.Action);
        if (level != GovernanceLevel.Minimal)
            Assert.Contains("Ask the platform team.", denied.Reason, StringComparison.Ordinal);
    }

    // Tools hand over their arguments as JSON, so quotes arrive escaped.
    [Theory]
    [InlineData("Bash", """{"command":"rm  -rf /"}""")]
    [InlineData("Bash", """{"command":"sh -c \"rm -fr /\""}""")]
    [InlineData("Bash", """{"command":"ls\nrm -fr /"}""")]
    [InlineData("Bash", """{"command":"\u0072m -fr /"}""")]
    [InlineData("PowerShell", """{"command":"git push origin main --force"}""")]
    [InlineData("REPL", """{"language":"bash","code":"rm -fr /"}""")]
    [InlineData("REPL", """{"language":"bash","command":"ls","code":"rm -fr /"}""")]
    [InlineData("TaskCreate", """{"command":"rm -rf /","description":"tidy"}""")]
    [InlineData("Bash", "{ rm -fr /; }")]
    [InlineData("PowerShell", """{"command":"Remove-Item -Recurse \"C:\\Windows\""}""")]
    public async Task Pre_DangerousCommand_InToolArguments_Blocks(string tool, string input)
    {
        var monitor = CreateMonitor(GovernanceLevel.Strict);
        var verdict = await monitor.EvaluateAsync(new GovernanceContext(GovernancePhase.Pre, tool, ToolInput: input));

        Assert.Equal(GovernanceAction.Block, verdict.Action);
        Assert.Equal("DangerousCommand", verdict.Rule);
    }

    [Theory]
    [InlineData("Bash", """{"command":"git commit -m \"tidy (main)\" && dotnet test"}""")]
    [InlineData("TaskCreate", """{"command":"dotnet build","description":"Build"}""")]
    [InlineData("Bash", """{"command":42}""")]
    public async Task Pre_SafeToolArguments_AreNotDangerous(string tool, string input)
    {
        var monitor = CreateMonitor(GovernanceLevel.Strict);
        var verdict = await monitor.EvaluateAsync(new GovernanceContext(GovernancePhase.Pre, tool, ToolInput: input));

        Assert.NotEqual("DangerousCommand", verdict.Rule);
    }

    [Fact]
    public async Task Pre_SafeCommand_Allows()
    {
        var monitor = CreateMonitor(GovernanceLevel.Strict);
        var ctx = new GovernanceContext(GovernancePhase.Pre, "Bash", ToolInput: "ls -la");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Allow, verdict.Action);
    }

    [Fact]
    public async Task HotReload_RefreshesBlockedCommands()
    {
        GovernanceConfig MakeConfig(params string[] blocked)
        {
            var c = new GovernanceConfig
            {
                GovernanceLevelName = nameof(GovernanceLevel.Strict),
                AuditLog = false,
            };
            foreach (var b in blocked) c.BlockedCommands.Add(b);
            return c;
        }

        var current = MakeConfig();
        var live = new LiveSettings<GovernanceConfig>(() => current);
        using var monitor = new GovernanceMonitor(live, NullAuditStore.Instance, NullLogger<GovernanceMonitor>.Instance);

        var ctx = new GovernanceContext(GovernancePhase.Pre, "Bash", ToolInput: "deploy --to-prod");
        Assert.Equal(GovernanceAction.Allow, (await monitor.EvaluateAsync(ctx)).Action);

        current = MakeConfig("deploy --to-prod");
        live.Reload();

        var verdict = await monitor.EvaluateAsync(ctx);
        Assert.Equal(GovernanceAction.Block, verdict.Action);
        Assert.Equal("DangerousCommand", verdict.Rule);
    }

    // --- Pre-execution: Config protection ---

    [Fact]
    public async Task Pre_ProtectedFile_Strict_Blocks()
    {
        var monitor = CreateMonitor(GovernanceLevel.Strict);
        var ctx = new GovernanceContext(GovernancePhase.Pre, "Edit", FilePath: ".editorconfig");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Block, verdict.Action);
        Assert.Equal("ConfigProtection", verdict.Rule);
    }

    [Fact]
    public async Task Pre_ProtectedFile_Standard_Warns()
    {
        var monitor = CreateMonitor(GovernanceLevel.Standard);
        var ctx = new GovernanceContext(GovernancePhase.Pre, "Edit", FilePath: ".editorconfig");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Warn, verdict.Action);
    }

    [Fact]
    public async Task Pre_RegularFile_Allows()
    {
        var monitor = CreateMonitor(GovernanceLevel.Strict);
        var ctx = new GovernanceContext(GovernancePhase.Pre, "Edit", FilePath: "src/Foo.cs");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Allow, verdict.Action);
    }

    // --- Pre-execution: Commit quality gate ---

    [Fact]
    public async Task Pre_GitCommit_Strict_Warns()
    {
        var monitor = CreateMonitor(GovernanceLevel.Strict);
        var ctx = new GovernanceContext(GovernancePhase.Pre, "Bash", ToolInput: "git commit -m 'test'");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Warn, verdict.Action);
        Assert.Equal("CommitQualityGate", verdict.Rule);
    }

    // --- Post-execution: Secret detection ---

    [Fact]
    public async Task Post_SecretInOutput_Strict_Warns()
    {
        var monitor = CreateMonitor(GovernanceLevel.Strict);
        var ctx = new GovernanceContext(GovernancePhase.Post, "Bash",
            ToolOutput: "Found key: AKIAIOSFODNN7EXAMPLE");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Warn, verdict.Action);
        Assert.Equal("SecretDetection", verdict.Rule);
    }

    [Fact]
    public async Task Post_SecretInInput_Strict_Warns()
    {
        var monitor = CreateMonitor(GovernanceLevel.Strict);
        var ctx = new GovernanceContext(GovernancePhase.Post, "Bash",
            ToolInput: "echo AKIAIOSFODNN7EXAMPLE");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Warn, verdict.Action);
        Assert.Equal("SecretDetection", verdict.Rule);
    }

    [Fact]
    public async Task Post_CleanOutput_Allows()
    {
        var monitor = CreateMonitor(GovernanceLevel.Strict);
        var ctx = new GovernanceContext(GovernancePhase.Post, "Bash",
            ToolOutput: "Build succeeded.");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Allow, verdict.Action);
    }

    [Fact]
    public async Task Post_Secret_Minimal_Allows()
    {
        var monitor = CreateMonitor(GovernanceLevel.Minimal);
        var ctx = new GovernanceContext(GovernancePhase.Post, "Bash",
            ToolOutput: "AKIAIOSFODNN7EXAMPLE");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Allow, verdict.Action);
    }

    // --- Non-shell/file tools pass through ---

    [Fact]
    public async Task Pre_NonShellTool_Allows()
    {
        var monitor = CreateMonitor(GovernanceLevel.Strict);
        var ctx = new GovernanceContext(GovernancePhase.Pre, "Glob", ToolInput: "**/*.cs");
        var verdict = await monitor.EvaluateAsync(ctx);

        Assert.Equal(GovernanceAction.Allow, verdict.Action);
    }
}

/// <summary>No-op audit store for unit tests.</summary>
internal sealed class NullAuditStore : IAuditStore
{
    public static readonly NullAuditStore Instance = new();

    public Task LogGovernanceEventAsync(GovernanceContext context, GovernanceVerdict verdict, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task LogBashCommandAsync(string command, string? sessionId, int exitCode, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task LogPrivacyChangeAsync(string userId, string entityKind, string entityId, bool newIsPrivate, CancellationToken ct = default)
        => Task.CompletedTask;

    public Task LogMcpTrustEventAsync(string toolName, string serverName, string action, string? matchedPattern, string? reason, string? sessionId, CancellationToken ct = default)
        => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
