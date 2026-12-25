using System.Text.Json;
using Sovrant.Agents.Abstractions;
using Sovrant.Agents.Models;
using Sovrant.Agents.Teams;
using Sovrant.Tools.Team;

namespace Sovrant.Agents.Tests.Tools.Team;

public sealed class TeamDelegateToolTests
{
    private static IAgent FakeFactory(TeamMemberInfo member) => new FakeAgent(member.Name);

    [Fact]
    public async Task ExecuteAsync_Unknown_Member_Returns_Error()
    {
        var registry = new InMemoryTeamRegistry();
        var system = new FakeOrchestrationSystem();
        var tool = new TeamDelegateTool(registry, system, FakeFactory);

        var input = JsonDocument.Parse("""{"member_id":"nonexistent","prompt":"test"}""").RootElement;
        var result = await tool.ExecuteAsync(input);

        Assert.Contains("Error", result, StringComparison.Ordinal);
        Assert.Contains("no team member", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_Missing_MemberId_Returns_Error()
    {
        var registry = new InMemoryTeamRegistry();
        var system = new FakeOrchestrationSystem();
        var tool = new TeamDelegateTool(registry, system, FakeFactory);

        var input = JsonDocument.Parse("""{"prompt":"test"}""").RootElement;
        var result = await tool.ExecuteAsync(input);

        Assert.Contains("Error", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_Missing_Prompt_Returns_Error()
    {
        var registry = new InMemoryTeamRegistry();
        var system = new FakeOrchestrationSystem();
        var tool = new TeamDelegateTool(registry, system, FakeFactory);

        registry.RegisterMember(new TeamMemberInfo
        {
            Id = "abc", Name = "alice", Role = AgentRole.General, SystemPrompt = "test",
        });

        var input = JsonDocument.Parse("""{"member_id":"abc"}""").RootElement;
        var result = await tool.ExecuteAsync(input);

        Assert.Contains("Error", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_Successful_Delegation_Updates_Status()
    {
        var registry = new InMemoryTeamRegistry();
        var system = new FakeOrchestrationSystem { Output = "Agent says hello." };
        var tool = new TeamDelegateTool(registry, system, FakeFactory);

        var member = new TeamMemberInfo
        {
            Id = "abc", Name = "alice", Role = AgentRole.General, SystemPrompt = "test",
        };
        registry.RegisterMember(member);

        var input = JsonDocument.Parse("""{"member_id":"abc","prompt":"say hello"}""").RootElement;
        var result = await tool.ExecuteAsync(input);

        Assert.Equal("Agent says hello.", result);
        Assert.Equal(TeamMemberStatus.Completed, member.Status);
        Assert.Equal("Agent says hello.", member.LastOutput);
    }

    [Fact]
    public async Task ExecuteAsync_Failed_Delegation_Updates_Status()
    {
        var registry = new InMemoryTeamRegistry();
        var system = new FakeOrchestrationSystem { Error = "Provider crashed" };
        var tool = new TeamDelegateTool(registry, system, FakeFactory);

        var member = new TeamMemberInfo
        {
            Id = "abc", Name = "bob", Role = AgentRole.General, SystemPrompt = "test",
        };
        registry.RegisterMember(member);

        var input = JsonDocument.Parse("""{"member_id":"abc","prompt":"crash"}""").RootElement;
        var result = await tool.ExecuteAsync(input);

        Assert.Contains("error", result, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(TeamMemberStatus.Failed, member.Status);
        Assert.Equal("Provider crashed", member.LastError);
    }

    [Fact]
    public async Task ExecuteAsync_Registers_Agent_Only_Once()
    {
        var registry = new InMemoryTeamRegistry();
        var registerCount = 0;
        var system = new FakeOrchestrationSystem { Output = "ok", OnRegister = () => registerCount++ };
        var tool = new TeamDelegateTool(registry, system, FakeFactory);

        var member = new TeamMemberInfo
        {
            Id = "abc", Name = "alice", Role = AgentRole.General, SystemPrompt = "test",
        };
        registry.RegisterMember(member);

        var input = JsonDocument.Parse("""{"member_id":"abc","prompt":"first"}""").RootElement;
        await tool.ExecuteAsync(input);
        await tool.ExecuteAsync(input);

        Assert.Equal(1, registerCount);
    }

    [Fact]
    public async Task Members_Of_Different_Teams_With_The_Same_Name_Are_Different_Agents()
    {
        var registry = new InMemoryTeamRegistry();
        using var coordinator = new Sovrant.Agents.Shared.OrchestrationCoordinator(
            Sovrant.Runtime.Workspaces.LiveSettings.Static(new Sovrant.Agents.Config.AgentSystemConfig()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Sovrant.Agents.Shared.OrchestrationCoordinator>.Instance);
        var system = new Sovrant.Agents.Shared.InProcessOrchestrationSystem(coordinator, new Sovrant.Agents.Shared.WorkspaceContext(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Sovrant.Agents.Shared.InProcessOrchestrationSystem>.Instance);
        var created = 0;
        var tool = new TeamDelegateTool(registry, system, m => { created++; return new EchoAgent(m); });
        foreach (var id in new[] { "one", "two" })
            registry.RegisterMember(new TeamMemberInfo { Id = id, Name = "reviewer", Role = AgentRole.General, SystemPrompt = $"prompt {id}" });

        async Task<string> Ask(string id) =>
            await tool.ExecuteAsync(JsonDocument.Parse($$"""{"member_id":"{{id}}","prompt":"go"}""").RootElement);

        Assert.Equal("prompt one", await Ask("one"));
        Assert.Equal("prompt two", await Ask("two"));
        Assert.Equal("prompt one", await Ask("one"));
        Assert.Equal(3, created); // a fresh agent for each task, so one conversation never sees another's
    }

    private sealed class EchoAgent(TeamMemberInfo member) : IAgent
    {
        public string Name => member.Name;
        public Task<AgentResult> HandleAsync(AgentTask task, CancellationToken ct = default) =>
            Task.FromResult(AgentResult.Ok(task.Id, member.SystemPrompt));
    }

    private sealed class FakeOrchestrationSystem : IOrchestrationSystem
    {
        public string? Output { get; init; }
        public string? Error { get; init; }
        public Action? OnRegister { get; init; }

        public void RegisterAgent(IAgent agent) => OnRegister?.Invoke();

        public Task<AgentResult> RunTaskAsync(AgentTask task, CancellationToken ct = default)
        {
            var result = Error is not null
                ? AgentResult.Fail(task.Id, Error)
                : AgentResult.Ok(task.Id, Output ?? string.Empty);
            return Task.FromResult(result);
        }

        public void CancelTask(string taskId) { }
        public Task ShutdownAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeAgent : IAgent
    {
        public string Name { get; }
        public FakeAgent(string name) => Name = name;
        public Task<AgentResult> HandleAsync(AgentTask task, CancellationToken ct = default) =>
            Task.FromResult(AgentResult.Ok(task.Id, "fake"));
    }
}
