using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Api.Types;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Tools;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Tests.Permissions;

/// <summary>Remembered command approvals (Phase 161, part C), over a real database and the real executor.</summary>
public sealed class RememberedApprovalTests : IAsyncLifetime
{
    private const string Admin = "admin";
    private const string Member = "member";
    private const string Chat = "chat-1";
    private const string OtherChat = "chat-2";

    private readonly string _root = Directory.CreateTempSubdirectory("sovrant-approvals-").FullName;
    private readonly SqliteStorageProvider _provider;
    private readonly SqliteRememberedApprovalStore _approvals;
    private readonly SqliteSessionStore _sessions;
    private readonly SqliteWorkspaceSettingsStore _settings;
    private readonly LiveSettings<GovernanceConfig> _live;
    private readonly LiveSettingsRegistry _registry = new();
    private readonly PerTurnApprovalCache _turn = new();
    private readonly ScriptedPerson _person = new();
    private readonly Clock _clock = new();

    public RememberedApprovalTests()
    {
        _provider = new(NullLogger<SqliteStorageProvider>.Instance, Path.Combine(_root, "test.db"));
        _approvals = new(_provider, _clock);
        _sessions = new(_provider);
        _settings = new(_provider);
        _live = new(() => GovernanceConfig.Load(_settings));
        _registry.Register(_live);
    }

    public async ValueTask InitializeAsync()
    {
        await _provider.InitializeAsync();
        var users = new SqliteUserStore(_provider, NullLogger<SqliteUserStore>.Instance);
        await users.CreateAsync(role: "admin", userId: Admin);
        await users.CreateAsync(userId: Member);
        foreach (var chat in new[] { Chat, OtherChat })
            await _sessions.AppendAsync(chat, new SessionEntry("e-" + chat, DateTimeOffset.UtcNow, "user", "hi"), Member);
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData("npm test")]
    [InlineData("npm run build")]
    [InlineData("dotnet build src/App.csproj")]
    [InlineData("dotnet test --filter \"Name~Folder\"")]
    [InlineData("git status")]
    [InlineData("ls -la /srv/projects")]
    [InlineData("cat docs/deploy.md")]
    [InlineData("python build.py")]
    [InlineData(@"dotnet build src\App.csproj")]
    public void APlainCommand_CanBeRemembered(string command) => Assert.Null(RememberableCommand.GetProblem(command));

    [Theory]
    [InlineData("")]
    [InlineData("npm test && rm x")]
    [InlineData("npm test; ls")]
    [InlineData("npm test\nls")]
    [InlineData("npm test > /etc/hosts")]
    [InlineData("npm test $(whoami)")]
    [InlineData("npm test `whoami`")]
    [InlineData("npm test $X")]
    [InlineData("echo \"unclosed")]
    [InlineData("NODE_OPTIONS=x npm test")]
    [InlineData("sh -c 'npm test'")]
    [InlineData("env npm test")]
    [InlineData("sudo ls")]
    [InlineData("pwsh -File a.ps1")]
    [InlineData("python -c 'import os'")]
    [InlineData("python -cimport")]
    [InlineData("node --eval=x")]
    [InlineData("python -m pip list")]
    [InlineData("npm install express")]
    [InlineData("npm i")]
    [InlineData("npm --prefix app install")]
    [InlineData("NPM.CMD publish")]
    [InlineData("yarn")]
    [InlineData("npx cowsay")]
    [InlineData("dotnet add package X")]
    [InlineData("curl example.com")]
    [InlineData("mytool https://example.com")]
    [InlineData("git push")]
    [InlineData("git -c core.pager=x log")]
    [InlineData("git reset --hard")]
    [InlineData("npm run deploy:prod")]
    [InlineData("make publish")]
    [InlineData("kubectl get pods")]
    [InlineData("rm a.txt")]
    [InlineData("\"r\"m a.txt")]
    [InlineData(@"r\m a.txt")]
    [InlineData("/bin/rm a.txt")]
    [InlineData("find . -delete")]
    [InlineData("npm\u00a0test")]
    public void AnythingElse_IsAskedEveryTime(string command) => Assert.NotNull(RememberableCommand.GetProblem(command));

    [Theory]
    [InlineData("npm test", "npm test")]
    [InlineData("npm test -- --watch", "npm test")]
    [InlineData("npm run build -- --prod", "npm run build")]
    [InlineData("dotnet build src/App.csproj", "dotnet build")]
    [InlineData("ls -la /srv", "ls -la /srv")]
    [InlineData("python \"my file.py\"", null)]
    [InlineData("npm", null)]
    public void APrefix_IsSuggested(string command, string? expected) => Assert.Equal(expected, RememberableCommand.SuggestPrefix(command));

    [Fact]
    public void APrefix_EndsAtAWord()
    {
        Assert.True(RememberableCommand.IsMatch("npm  test -- --watch", "npm test"));
        Assert.False(RememberableCommand.IsMatch("npm testing", "npm test"));
        Assert.False(RememberableCommand.IsMatch("/tmp/npm test", "npm test"));
        Assert.NotNull(RememberableCommand.GetPrefixProblem("python"));
        Assert.NotNull(RememberableCommand.GetPrefixProblem("npm install"));
        Assert.NotNull(RememberableCommand.GetPrefixProblem(" "));
    }

    [Fact]
    public async Task AllowOnce_AsksAgain()
    {
        await RunAsync("npm test", ConfirmationDecision.AllowOnce);
        await RunAsync("npm test", ConfirmationDecision.AllowOnce);
        Assert.Equal(2, _person.Asked.Count);
    }

    [Fact]
    public async Task AllowForThisChat_CoversTheSameCommandInThisChatOnly()
    {
        await RunAsync("npm test", ConfirmationDecision.AllowForChat);
        await RunAsync("npm   test");
        await RunAsync("npm test", tool: "TaskCreate");
        Assert.Single(_person.Asked);

        await RunAsync("npm test -- --watch", ConfirmationDecision.AllowOnce);
        await RunAsync("npm test", ConfirmationDecision.AllowOnce, chat: OtherChat);
        Assert.Equal(3, _person.Asked.Count);
    }

    [Fact]
    public async Task AllowForAnHour_CoversEveryChat_AndEnds()
    {
        await RunAsync("npm test", ConfirmationDecision.AllowForHour);
        _clock.Now += TimeSpan.FromMinutes(59);
        await RunAsync("npm test", chat: OtherChat);
        Assert.Single(_person.Asked);

        _clock.Now += TimeSpan.FromMinutes(2);
        await RunAsync("npm test", ConfirmationDecision.AllowOnce);
        Assert.Equal(2, _person.Asked.Count);
    }

    [Fact]
    public async Task Settings_ListsAndRevokes()
    {
        await RunAsync("npm test", ConfirmationDecision.AllowForChat);
        await RunAsync("dotnet build", ConfirmationDecision.AllowForHour);
        var service = new RememberedApprovalService(_approvals, _sessions, null!, _clock);

        var items = await service.ListAsync(Member);
        Assert.Equal(["dotnet build", "npm test"], items.Select(i => i.Value).Order(StringComparer.Ordinal));
        Assert.Contains(items, i => i.Holds == "All your chats, 60 min left");
        Assert.Equal(2, await service.CountCommandsAsync());
        Assert.Empty(await service.ListAsync(Admin));

        var saved = items.Single(i => i.Value == "npm test");
        await service.RevokeAsync(Admin, saved.Id); // someone else's
        await RunAsync("npm test");
        await service.RevokeAsync(Member, saved.Id);
        await RunAsync("npm test", ConfirmationDecision.AllowOnce);
        Assert.Equal(3, _person.Asked.Count);
    }

    [Fact]
    public async Task ACommandThatCannotBeRemembered_OffersNothing_AndIsNotRemembered()
    {
        await RunAsync("npm install express", ConfirmationDecision.AllowForChat);
        await RunAsync("npm install express", ConfirmationDecision.AllowOnce);

        Assert.Equal(2, _person.Asked.Count);
        Assert.StartsWith("Package installs", _person.Asked[0].CannotRemember, StringComparison.Ordinal);
        Assert.Empty(await _approvals.ListAsync(Member));
    }

    [Fact]
    public async Task AllowForTurn_DoesNotCoverACommandThatIsAskedEveryTime()
    {
        using var turn = _turn.BeginTurn();
        await RunAsync("npm test", ConfirmationDecision.AllowForTurn);
        await RunAsync("npm run build");
        Assert.Single(_person.Asked);

        await RunAsync("npm install express", ConfirmationDecision.AllowOnce);
        Assert.Equal(2, _person.Asked.Count);
    }

    [Fact]
    public async Task OnlyAnAdmin_CanAlwaysAllow()
    {
        await RunAsync("npm test", ConfirmationDecision.AlwaysAllow);
        Assert.Null(_person.Asked[0].AlwaysPrefix);
        Assert.Empty(_live.Current.AlwaysAllowedCommands);

        await RunAsync("npm test", ConfirmationDecision.AlwaysAllow, user: Admin);
        Assert.Equal("npm test", _person.Asked[1].AlwaysPrefix);
        Assert.Equal(["npm test"], _live.Current.AlwaysAllowedCommands);

        await RunAsync("npm test -- --watch");
        await RunAsync("npm test && ls", ConfirmationDecision.AllowOnce);
        Assert.Equal(3, _person.Asked.Count);
    }

    [Fact]
    public async Task ARule_BeatsWhatWasRemembered()
    {
        await RunAsync("npm test", ConfirmationDecision.AllowForChat);

        await SaveRuleAsync(CommandRuleAction.Ask);
        await RunAsync("npm test", ConfirmationDecision.AllowForChat);
        Assert.Equal(2, _person.Asked.Count);
        Assert.NotNull(_person.Asked[1].CannotRemember);

        await SaveRuleAsync(CommandRuleAction.Deny);
        Assert.True((await CallAsync("npm test")).IsError);
        Assert.Equal(2, _person.Asked.Count);
    }

    private async Task SaveRuleAsync(CommandRuleAction action)
    {
        var config = new GovernanceConfig();
        config.CommandRules.Add(new("npm", "test", Action: action));
        config.AlwaysAllowedCommands.Add("npm test");
        await config.SaveToStoreAsync(_settings);
        _registry.ReloadAll();
    }

    /// <summary>Runs a command that has to succeed. Without an answer, nobody may be asked.</summary>
    private async Task RunAsync(string command, ConfirmationDecision? answer = null, string user = Member, string chat = Chat, string tool = "Bash")
    {
        _person.Answer = answer;
        var result = await CallAsync(command, user, chat, tool);
        Assert.False(result.IsError, result.Output);
    }

    private async Task<ToolExecutionResult> CallAsync(string command, string user = Member, string chat = Chat, string tool = "Bash")
    {
        var tools = new InMemoryToolRegistry();
        tools.Register(new ToolDefinition(tool, JsonDocument.Parse("{}").RootElement), (_, _) => Task.FromResult("done"));
        var monitor = new GovernanceMonitor(_live, Governance.NullAuditStore.Instance, NullLogger<GovernanceMonitor>.Instance);
        var gate = new CommandApprovalGate(_approvals, _sessions, new SqliteUserStore(_provider, NullLogger<SqliteUserStore>.Instance), _live, _settings, _registry);
        var executor = new DefaultToolExecutor(tools, new ModeAwarePermissionPolicy(PermissionMode.Default), monitor, _person,
            NullLogger<DefaultToolExecutor>.Instance, _turn, null, null, null, null, null, gate);

        using var session = SessionContext.Push(new SessionConfig { SessionId = chat, OwnerUserId = user });
        return await executor.ExecuteAsync(tool, JsonSerializer.SerializeToElement(new { command }));
    }

    private sealed class ScriptedPerson : IToolConfirmationHandler
    {
        public ConfirmationDecision? Answer { get; set; }
        public List<CommandApprovalOptions> Asked { get; } = [];

        public Task<ConfirmationDecision> RequestConfirmationAsync(string toolName, JsonElement input, CancellationToken ct) =>
            throw new InvalidOperationException("Shell commands have their own question.");

        public Task<ConfirmationDecision> RequestCommandAsync(string toolName, JsonElement input, CommandApprovalOptions options, CancellationToken ct)
        {
            Asked.Add(options);
            return Task.FromResult(Answer ?? ConfirmationDecision.Deny);
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
