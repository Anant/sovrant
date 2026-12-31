using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Tests.Governance;

/// <summary>Phase 161, part A: the admin's folder limit and refused system folders.</summary>
public sealed class FolderLimitTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("folder-limit-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static GovernanceConfig Config(string[]? allowed = null, string[]? blocked = null, string[]? system = null, string level = "standard")
    {
        var config = new GovernanceConfig { GovernanceLevelName = level, AuditLog = false };
        foreach (var l in allowed ?? []) config.AllowedLocations.Add(l);
        foreach (var l in blocked ?? []) config.BlockedLocations.Add(l);
        foreach (var l in system ?? []) config.AllowedSystemFolders.Add(l);
        return config;
    }

    private static async Task<GovernanceVerdict> Run(GovernanceConfig config, string tool, object input)
    {
        using var monitor = new GovernanceMonitor(LiveSettings.Static(config), NullAuditStore.Instance, NullLogger<GovernanceMonitor>.Instance);
        return await monitor.EvaluateAsync(new GovernanceContext(GovernancePhase.Pre, tool, JsonSerializer.Serialize(input)));
    }

    [Theory]
    [InlineData(@"C:\Projects\site\src\app.ts", FolderOutcome.Allowed)]
    [InlineData(@"c:\projects\site", FolderOutcome.Allowed)]
    [InlineData(@"C:\Projects", FolderOutcome.Allowed)]
    [InlineData(@"C:\ProjectsOld\a.txt", FolderOutcome.NotAllowed)]
    [InlineData(@"C:\Projects\..\Other\a.txt", FolderOutcome.NotAllowed)]
    [InlineData(@"C:\Projects\secrets\key.pem", FolderOutcome.Blocked)]
    [InlineData(@"C:\Projects\site\..\Secrets\key.pem", FolderOutcome.Blocked)]
    [InlineData(@"C:\Users\alex\Documents\a.md", FolderOutcome.Allowed)]
    [InlineData(@"C:\Users\alex\AppData\Roaming\app.json", FolderOutcome.NotAllowed)]
    [InlineData(@"C:\Users\a\b\Documents\a.md", FolderOutcome.NotAllowed)]
    [InlineData(@"C:\Windows\System32\drivers\etc\hosts", FolderOutcome.SystemFolder)]
    public void Check_WindowsPaths(string path, FolderOutcome expected)
    {
        var config = Config([@"C:\Projects\**", @"C:\Users\*\Documents\**"], [@"C:\Projects\secrets"]);

        Assert.Equal(expected, FolderRules.Check(config, path).Outcome);
    }

    [Theory]
    [InlineData("/data/projects/a.txt", FolderOutcome.Allowed)]
    [InlineData("/data/projects/../other/a.txt", FolderOutcome.NotAllowed)]
    [InlineData("/etc/passwd", FolderOutcome.SystemFolder)]
    [InlineData("/", FolderOutcome.SystemFolder)]
    public void Check_UnixPaths(string path, FolderOutcome expected)
    {
        if (OperatingSystem.IsWindows()) return;

        Assert.Equal(expected, FolderRules.Check(Config(["/data/projects/**"]), path).Outcome);
    }

    [Fact]
    public void ALinkOutOfAnAllowedFolder_IsNotAllowed()
    {
        if (OperatingSystem.IsWindows()) return; // Making links needs extra rights there.
        var allowed = Directory.CreateDirectory(Path.Combine(_root, "allowed")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(allowed, "way-out"), outside);
        Directory.CreateSymbolicLink(Path.Combine(allowed, "loop"), Path.Combine(allowed, "loop"));
        Directory.CreateSymbolicLink(Path.Combine(_root, "way-in"), allowed);
        var config = Config([Path.Combine(allowed, "**")]);

        Assert.Equal(FolderOutcome.NotAllowed, FolderRules.Check(config, Path.Combine(allowed, "way-out", "new", "a.txt")).Outcome);
        Assert.Equal(FolderOutcome.NotAllowed, FolderRules.Check(config, Path.Combine(allowed, "loop", "a.txt")).Outcome);
        Assert.Equal(FolderOutcome.Allowed, FolderRules.Check(config, Path.Combine(allowed, "new", "a.txt")).Outcome);
        // An allowed or blocked location may itself be reached through a link.
        Assert.Equal(FolderOutcome.Allowed, FolderRules.Check(Config([Path.Combine(_root, "way-in")]), Path.Combine(allowed, "a.txt")).Outcome);
        Assert.Equal(FolderOutcome.Blocked, FolderRules.Check(Config(blocked: [Path.Combine(_root, "way-in")]), Path.Combine(allowed, "a.txt")).Outcome);
    }

    [Fact]
    public void AnException_AllowsThatSystemFolderOnly_AndABlockStillWins()
    {
        Assert.Equal(FolderOutcome.Allowed, FolderRules.Check(Config(system: [@"C:\Windows\Fonts"]), @"C:\Windows\Fonts\a.ttf").Outcome);
        Assert.Equal(FolderOutcome.SystemFolder, FolderRules.Check(Config(system: [@"C:\Windows\Fonts"]), @"C:\Windows\a.txt").Outcome);
        Assert.Equal(FolderOutcome.Blocked,
            FolderRules.Check(Config(blocked: [@"C:\Windows"], system: [@"C:\Windows\Fonts"]), @"C:\Windows\Fonts\a.ttf").Outcome);
    }

    [Theory]
    [InlineData("Read", "file_path")]
    [InlineData("Write", "file_path")]
    [InlineData("Edit", "file_path")]
    [InlineData("NotebookEdit", "notebook_path")]
    [InlineData("Glob", "path")]
    [InlineData("Grep", "path")]
    [InlineData("LS", "path")]
    public async Task WithALimit_FileToolsStayInside_AtEveryLevel(string tool, string property)
    {
        foreach (var level in new[] { "minimal", "standard", "strict" })
        {
            var config = Config([Path.Combine(_root, "**")], level: level);

            var outside = await Run(config, tool, new Dictionary<string, string> { [property] = _root + "-other" });
            Assert.Equal(GovernanceAction.Block, outside.Action);
            Assert.Equal("directory_access_denied", outside.Rule);
            var inside = await Run(config, tool, new Dictionary<string, string> { [property] = Path.Combine(_root, "a") });
            Assert.Equal(GovernanceAction.Allow, inside.Action);
        }
    }

    [Fact]
    public async Task ASearchWithoutAPath_OrWithAPatternThatClimbsOut_IsChecked()
    {
        var config = Config([Path.Combine(_root, "**")]);

        Assert.Equal(GovernanceAction.Block, (await Run(config, "LS", new { })).Action);
        Assert.Equal(GovernanceAction.Block, (await Run(config, "Glob", new { path = _root, pattern = "../../**/*.txt" })).Action);
        Assert.Equal(GovernanceAction.Allow, (await Run(config, "Glob", new { path = _root, pattern = "**/*.txt" })).Action);
    }

    [Theory]
    [InlineData("cat /data/other/a.txt")]
    [InlineData("cd /data/other && ls")]
    [InlineData("sh -c 'cat /data/other/a.txt'")]
    [InlineData("timeout 5 cat /data/other/a.txt")]
    [InlineData("tar --file=/data/other/a.tar -x")]
    [InlineData("echo hi > /data/other/a.txt")]
    [InlineData("echo hi 2>/data/other/a.txt")]
    [InlineData("cat ~/.ssh/id_rsa")]
    [InlineData("cat $HOME/.ssh/id_rsa")]
    [InlineData("cat /data/projects/../other/a.txt")]
    [InlineData(@"Get-Content C:\Other\a.txt")]
    [InlineData(@"type ""C:\Program Files\a.txt""")]
    public async Task WithALimit_ACommandThatNamesAnotherPlace_IsBlocked(string command)
    {
        if (OperatingSystem.IsWindows()) return;
        var verdict = await Run(Config(["/data/projects/**"]), "Bash", new { command });

        Assert.Equal(GovernanceAction.Block, verdict.Action);
        Assert.Equal("directory_access_denied", verdict.Rule);
    }

    [Theory]
    [InlineData("cat /data/projects/a.txt > /dev/null 2>&1")]
    [InlineData("/usr/bin/python3 /data/projects/a.py")]
    [InlineData("sudo /usr/bin/ls /data/projects")]
    [InlineData("curl https://example.com/etc/passwd")]
    [InlineData("npm test")]
    [InlineData("dotnet build -c Release")]
    public async Task WithALimit_OtherCommandsRun(string command)
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal(GovernanceAction.Allow, (await Run(Config(["/data/projects/**"]), "Bash", new { command })).Action);
    }

    [Fact]
    public async Task WithNoLimit_OnlySavingIntoASystemFolderIsRefused()
    {
        if (OperatingSystem.IsWindows()) return;

        Assert.Equal(GovernanceAction.Allow, (await Run(Config(), "Read", new { file_path = "/etc/hostname" })).Action);
        Assert.Equal(GovernanceAction.Allow, (await Run(Config(), "Bash", new { command = "cat /etc/hostname" })).Action);
        Assert.Equal(GovernanceAction.Allow, (await Run(Config(), "Write", new { file_path = "/data/anywhere/a.txt" })).Action);
        Assert.Equal(GovernanceAction.Block, (await Run(Config(), "Write", new { file_path = "/etc/hosts" })).Action);
        Assert.Equal(GovernanceAction.Block, (await Run(Config(), "Bash", new { command = "echo x >> /etc/hosts" })).Action);
        Assert.Equal(GovernanceAction.Allow, (await Run(Config(system: ["/etc"]), "Write", new { file_path = "/etc/hosts" })).Action);
    }

    [Fact]
    public void ALocationThatCannotWork_IsRefusedOnSave()
    {
        Assert.Throws<ArgumentException>(() => Config(["Projects/**"]).Validate());
        Assert.Throws<ArgumentException>(() => Config(system: ["/data/projects"]).Validate());
        Config([@"C:\Projects\**", "/srv/**", "~/work"], system: [@"C:\Windows\Fonts"]).Validate();
    }

    [Fact]
    public void SearchTools_CanAskWhichFilesToLeaveOut()
    {
        var access = new GovernanceFolderAccess(LiveSettings.Static(Config(blocked: [Path.Combine(_root, "secret")])));

        Assert.False(access.CanRead(Path.Combine(_root, "secret", "key.pem")));
        Assert.True(access.CanRead(Path.Combine(_root, "notes.md")));
    }
}
