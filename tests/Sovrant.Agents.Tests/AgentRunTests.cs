using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Agents.Models;
using Sovrant.Agents.Orchestration;
using Sovrant.Agents.Shared;
using Sovrant.Agents.Swarm;
using Sovrant.Agents.Teams;
using Sovrant.Agents.Templates;
using Sovrant.Api.Routing;
using Sovrant.Api.Types;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Tools;
using static Sovrant.Agents.Tests.ScriptedModel;

namespace Sovrant.Agents.Tests;

/// <summary>Agents, swarms and teams run for real, with a scripted model behind them.</summary>
public sealed class AgentRunTests
{
    // ── A single agent ──────────────────────────────────────────────────

    [Fact]
    public async Task An_Agent_Has_Its_Tools_Whatever_The_Task_Says()
    {
        var app = new App((_, _) => Reply("ok"));

        await app.Factory.Create("a", AgentRole.General).HandleAsync(AgentTask.Create("Summarise"));

        Assert.NotNull(app.Model.Requests.Single().Tools);
    }

    [Fact]
    public async Task An_Agent_Cannot_Use_A_Tool_It_Was_Not_Given()
    {
        var app = new App((r, _) => r.Messages.Count == 1 ? Call("Write") : Reply("done"));

        await app.Factory.Create("a", AgentRole.General, allowedTools: ["Read"]).HandleAsync(AgentTask.Create("Read the file"));

        Assert.Empty(app.ToolCalls);
    }

    [Fact]
    public async Task An_Agents_Own_Model_Wins_Over_The_Chats()
    {
        var app = new App((_, _) => Reply("ok"));
        using var chat = SessionContext.Push(new SessionConfig { Model = "chat-model" });

        await app.Factory.Create(Member("m1", "ana", model: "agent-model")).HandleAsync(AgentTask.Create("go"));
        await app.Factory.Create(Member("m2", "bo")).HandleAsync(AgentTask.Create("go"));

        Assert.Equal(["agent-model", "chat-model"], app.Model.Requests.Select(r => r.Model));
    }

    [Fact]
    public async Task A_Failed_Agent_Hands_Back_What_It_Had_Written()
    {
        var app = new App((r, _) => r.Messages.Count == 1
            ? Task.FromResult(new Answer("I read half of it.", "Read")) : throw new InvalidOperationException("no credit"));

        var result = await app.Factory.Create("a", AgentRole.General).HandleAsync(AgentTask.Create("read the file"));

        Assert.False(result.Success);
        Assert.Equal("I read half of it.", result.Output);
    }

    // ── Swarms ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Two_Tasks_Changing_One_File_Both_Run_One_After_The_Other()
    {
        int running = 0, together = 0;
        var app = new App(async (_, ct) =>
        {
            together = Math.Max(together, Interlocked.Increment(ref running));
            await Task.Delay(50, ct);
            Interlocked.Decrement(ref running);
            return new Answer("ok");
        });

        var result = await app.Swarm.ExecuteAsync(Plan("s1", Node("t1", file: "a.md"), Node("t2", file: "a.md")), new SwarmConfig());

        Assert.All(result.Tasks, t => Assert.Equal(SwarmTaskStatus.Completed, t.Status));
        Assert.Equal(1, together);
        Assert.Equal(SwarmStatus.Completed, result.Status);
    }

    [Fact]
    public async Task One_Swarm_Finishing_Leaves_Another_Swarms_File_Locks_Alone()
    {
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var app = new App(async (r, _) =>
        {
            if (!PromptOf(r).Contains("slow", StringComparison.Ordinal)) return new Answer("ok");
            started.TrySetResult();
            await release.Task;
            return new Answer("ok");
        });
        var slow = app.Swarm.ExecuteAsync(Plan("s1", Node("t1", "slow", file: "/tmp/shared.md")), new SwarmConfig());
        await started.Task;

        await app.Swarm.ExecuteAsync(Plan("s2", Node("t1", "quick")), new SwarmConfig());
        Assert.NotNull(app.Locks.GetHolder("/tmp/shared.md"));

        // The same task id in another swarm is another task.
        var other = await app.Swarm.ExecuteAsync(Plan("s3", Node("t1", "wants it", file: "/tmp/shared.md")), new SwarmConfig());
        Assert.Equal(SwarmStatus.Failed, other.Status);

        release.SetResult();
        Assert.Equal(SwarmStatus.Completed, (await slow).Status);
        Assert.Empty(app.Locks.Snapshot());
    }

    [Fact]
    public async Task A_File_Named_Without_A_Folder_Is_Locked_Where_The_Agent_Writes_It()
    {
        App? app = null;
        string? holder = null;
        app = new App(async (r, _) =>
        {
            var folder = PromptOf(r).Split("Output directory: ")[1].Split('\n')[0].Trim();
            holder = app!.Locks.GetHolder(Path.Combine(folder, "a.md"));
            await Task.Yield();
            return new Answer("ok");
        });

        await app.Swarm.ExecuteAsync(Plan("s1", Node("t1", file: "a.md")), new SwarmConfig());

        Assert.NotNull(holder);
    }

    [Fact]
    public async Task A_Stopped_Swarm_Is_Cancelled_And_Not_Tried_Again()
    {
        using var stop = new CancellationTokenSource();
        var app = new App(async (_, ct) => { await stop.CancelAsync(); await Task.Delay(Timeout.Infinite, ct); return new Answer(); });
        var plan = Plan("s1", Node("t1"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => app.Swarm.ExecuteAsync(plan, new SwarmConfig { MaxRetries = 3 }, ct: stop.Token));

        Assert.Single(app.Model.Requests);
        Assert.Equal(SwarmStatus.Cancelled, app.Tracker.Get("s1")!.Status);
        Assert.Contains(app.Events, e => e.EventType == nameof(SwarmEvent.SwarmCompleted));
    }

    [Fact]
    public async Task A_Task_That_Takes_Too_Long_Says_So()
    {
        var app = new App(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new Answer(); });
        var plan = Plan("s1", Node("t1"));

        await app.Swarm.ExecuteAsync(plan, new SwarmConfig { TaskTimeoutSeconds = 1, MaxRetries = 0 });

        Assert.Contains("timed out", plan.Tasks[0].Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tokens_Are_The_Ones_The_Model_Reported()
    {
        var app = new App((_, _) => Reply("ok"));

        var result = await app.Swarm.ExecuteAsync(Plan("s1", Node("t1"), Node("t2")), new SwarmConfig());

        Assert.Equal(2100, result.TotalTokensUsed);
    }

    // ── Teams ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Every_Member_Of_A_Team_Works_On_The_Goal()
    {
        var app = new App((_, _) => Reply("ok"));
        app.AddTeam("team", TeamRunMode.Parallel, "ana", "bo");

        var run = await app.Orchestrator.RunAsync(Request("team"));

        Assert.Equal(["I am ana", "I am bo"], app.Model.Requests.Select(Who).Order());
        Assert.Equal(SwarmStatus.Completed, run.SwarmResult.Status);
        Assert.Equal((2000, 100), app.Ledger.Tokens);
    }

    [Fact]
    public async Task A_Sequential_Team_Builds_On_The_Member_Before()
    {
        var app = new App((r, _) => Reply("work of " + Who(r)));
        app.AddTeam("team", TeamRunMode.Sequential, "ana", "bo");

        await app.Orchestrator.RunAsync(Request("team"));

        Assert.Equal(["I am ana", "I am bo"], app.Model.Requests.Select(Who));
        Assert.Contains("work of I am ana", PromptOf(app.Model.Requests.Last()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Member_Is_Taken_From_The_Runs_Own_Team()
    {
        var app = new App((_, _) => Reply("ok"));
        app.AddTeam("other", TeamRunMode.Parallel, "coder");
        app.AddTeam("team", TeamRunMode.Parallel, "ana");
        var plan = Plan("s1", Node("t1"));
        plan.TeamId = "team";
        plan.Tasks[0].AgentTemplate = "coder"; // only the other team has a member with this name

        await app.Swarm.ExecuteAsync(plan, new SwarmConfig());

        Assert.NotEqual("I am coder", Who(app.Model.Requests.Single()));
    }

    [Fact]
    public async Task A_Stopped_Run_Is_Listed_As_Cancelled()
    {
        using var stop = new CancellationTokenSource();
        var app = new App(async (_, ct) => { await stop.CancelAsync(); await Task.Delay(Timeout.Infinite, ct); return new Answer(); });
        app.AddTeam("team", TeamRunMode.Parallel, "ana");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => app.Orchestrator.RunAsync(Request("team"), stop.Token));

        Assert.Equal("cancelled", app.Ledger.Status);
    }

    [Fact]
    public void More_Tasks_Than_Members_Are_Shared_Out()
    {
        var app = new App((_, _) => Reply("ok"));
        app.AddTeam("team", TeamRunMode.Parallel, "ana", "bo");

        var picks = EnsembleSelector.SelectMembers([Node("1"), Node("2"), Node("3"), Node("4")], ["team"], app.Teams);

        Assert.Equal(["ana", "ana", "bo", "bo"], picks.Values.Select(m => m?.Name).Order());
    }

    // ── Review ──────────────────────────────────────────────────────────

    [Fact]
    public async Task A_Second_Attempt_Knows_What_The_Reviewer_Said()
    {
        var app = new App((_, _) => Reply("ok"));
        app.AddTeam("team", TeamRunMode.Parallel, "ana");
        app.Gate.Verdicts = new([new QualityVerdict(3, "fail", "The totals are missing."), new QualityVerdict(9, "pass", "")]);

        await app.Orchestrator.RunAsync(Request("team", review: true));

        Assert.Equal(2, app.Model.Requests.Count);
        Assert.Contains("The totals are missing.", PromptOf(app.Model.Requests.Last()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Review_That_Failed_Does_Not_Repeat_The_Work()
    {
        var app = new App((_, _) => Reply("ok"));
        app.AddTeam("team", TeamRunMode.Parallel, "ana");
        app.Gate.Verdicts = new([new QualityVerdict(0, "error", "no credit"), new QualityVerdict(0, "error", "no credit")]);

        await app.Orchestrator.RunAsync(Request("team", review: true));

        Assert.Single(app.Model.Requests);
    }

    [Fact]
    public void Repeated_Task_Ids_Are_Made_Unique()
    {
        var tasks = LlmSwarmDecomposer.ParseTaskArray("""[{"id":"a"},{"id":"a"},{"id":""}]""");
        LlmSwarmDecomposer.AssignWaves(tasks);

        Assert.Equal(["a", "a-2", "task-03"], tasks.Select(t => t.Id));
    }

    // ── Helpers ─────────────────────────────────────────────────────────

    private static Task<Answer> Reply(string text) => Task.FromResult(new Answer(text));
    private static Task<Answer> Call(string tool) => Task.FromResult(new Answer(Tool: tool));
    private static string Who(MessagesRequest r) => r.System!.Split('\n').FirstOrDefault(l => l.StartsWith("I am ", StringComparison.Ordinal)) ?? "";

    private static SwarmTaskNode Node(string id, string description = "work", string? file = null) =>
        new() { Id = id, Description = description, FilesToModify = file is null ? [] : [file] };

    private static SwarmPlan Plan(string id, params SwarmTaskNode[] tasks) =>
        new() { Id = id, OriginalPrompt = "goal", Tasks = [.. tasks], WaveCount = 1 };

    private static TeamMemberInfo Member(string id, string name, string? team = null, string? model = null) =>
        new() { Id = id, Name = name, Role = AgentRole.General, SystemPrompt = $"\nI am {name}\n", TeamId = team, Model = model };

    private static EnsembleRunRequest Request(string team, bool review = false) =>
        new() { Goal = "write the report", TeamId = team, WorkspaceId = "w", UserId = "u", QualityGate = review };

    /// <summary>The agents library as the apps wire it, with the model, tools and storage replaced.</summary>
    private sealed class App
    {
        public App(Func<MessagesRequest, CancellationToken, Task<Answer>> model)
        {
            Model = new ScriptedModel(model);
            var tools = new InMemoryToolRegistry();
            foreach (var name in new[] { "Read", "Write" })
                tools.Register(new ToolDefinition(name, JsonDocument.Parse("{}").RootElement), (_, _) => Task.FromResult("ok"));
            var executor = Stub<IToolExecutor>.With(args =>
            {
                ToolCalls.Enqueue((string)args[0]!);
                return Task.FromResult(new ToolExecutionResult(true, "ok"));
            });
            var events = Stub<ISwarmEventStore>.With(args =>
            {
                ((CancellationToken)args[1]!).ThrowIfCancellationRequested(); // as a database does
                Events.Enqueue((SwarmEventRecord)args[0]!);
                return Task.CompletedTask;
            });
            var services = new ServiceCollection().AddLogging()
                .AddSingleton<ISmartRouter>(Model).AddSingleton(executor).AddSingleton<IToolRegistry>(tools)
                .AddSingleton(Stub<ISessionStore>.With(_ => Task.CompletedTask)).AddSingleton(new SovrantConfig { Model = "default-model" })
                .BuildServiceProvider();
            Factory = new SovrantAgentFactory(services, NullLoggerFactory.Instance);
            Swarm = new SwarmOrchestrator(Factory, new AgentTemplateRegistry(NullLogger<AgentTemplateRegistry>.Instance), Teams, Locks,
                Tracker, new SwarmSession(events), tools, new WorkspaceContext(), NullLogger<SwarmOrchestrator>.Instance);
            Orchestrator = new AgentOrchestrator(Swarm, Stub<ISwarmDecomposer>.With(_ => throw new InvalidOperationException("not expected")), Teams, Ledger, Gate, new SwarmConfig(),
                NullLogger<AgentOrchestrator>.Instance);
        }

        public ScriptedModel Model { get; }
        public ConcurrentQueue<string> ToolCalls { get; } = [];
        public ConcurrentQueue<SwarmEventRecord> Events { get; } = [];
        public FileLockManager Locks { get; } = new();
        public SwarmStateTracker Tracker { get; } = new();
        public Registry Teams { get; } = new();
        public LastRun Ledger { get; } = new();
        public Reviewer Gate { get; } = new();
        public SovrantAgentFactory Factory { get; }
        public SwarmOrchestrator Swarm { get; }
        public AgentOrchestrator Orchestrator { get; }

        public void AddTeam(string id, TeamRunMode mode, params string[] members)
        {
            Teams.CreateTeam(new TeamInfo(id, "w", null, id, null, "user", "u", DateTimeOffset.UtcNow) { RunMode = mode });
            foreach (var name in members)
                Teams.RegisterMember(Member($"{id}-{name}", name, id));
        }
    }

    /// <summary>An interface answered by one function, for the few calls these tests make.</summary>
    private class Stub<T> : DispatchProxy where T : class
    {
        private Func<object?[], object?> _answer = _ => null;

        public static T With(Func<object?[], object?> answer)
        {
            var stub = Create<T, Stub<T>>();
            ((Stub<T>)(object)stub)._answer = answer;
            return stub;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => _answer(args ?? []);
    }

    private sealed class Reviewer : ISwarmQualityGate
    {
        public Queue<QualityVerdict> Verdicts { get; set; } = [];
        public Task<QualityVerdict> ReviewAsync(string swarmId, string originalPrompt, string combinedOutput, CancellationToken ct = default) =>
            Task.FromResult(Verdicts.Dequeue());
    }

    private sealed class Registry : ITeamRegistry
    {
        private readonly List<TeamInfo> _teams = [];
        private readonly List<TeamMemberInfo> _members = [];
        public string CreateTeam(TeamInfo team) { _teams.Add(team); return team.Id; }
        public TeamInfo? GetTeam(string teamId) => _teams.Find(t => t.Id == teamId);
        public string RegisterMember(TeamMemberInfo member) { _members.Add(member); return member.Id; }
        public bool RemoveMember(string memberId) => _members.RemoveAll(m => m.Id == memberId) > 0;
        public TeamMemberInfo? GetMember(string memberId) => _members.Find(m => m.Id == memberId);
        public IReadOnlyList<TeamMemberInfo> GetAllMembers() => _members;
        public IReadOnlyList<TeamMemberInfo> GetTeamMembers(string teamId) => _members.FindAll(m => m.TeamId == teamId);
    }

    private sealed class LastRun : IAgentRunStore
    {
        public string? Status { get; private set; }
        public (int Input, int Output) Tokens { get; private set; }
        public Task<AgentRunRecord> CreateAsync(AgentRunRecord run, CancellationToken ct = default) => Task.FromResult(run);
        public Task<AgentRunRecord?> GetAsync(string runId, CancellationToken ct = default) => Task.FromResult<AgentRunRecord?>(null);
        public Task UpdateStatusAsync(string runId, string status, int inputTokens = 0, int outputTokens = 0, decimal? costUsd = null, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            (Status, Tokens) = (status, (inputTokens, outputTokens));
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<AgentRunRecord>> ListAsync(AgentRunFilter? filter = null, int limit = 50, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AgentRunRecord>>([]);
        public Task UpdatePrivacyAsync(string runId, string ownerUserId, bool isPrivate, CancellationToken ct = default) => Task.CompletedTask;
    }
}
