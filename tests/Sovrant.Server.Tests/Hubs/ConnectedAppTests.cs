using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Agents.Templates;
using Sovrant.Api.Routing;
using Sovrant.Client.Remote;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Users;
using Sovrant.Runtime.Workspaces;
using Sovrant.Server.ServerConfig;

namespace Sovrant.Server.Tests.Hubs;

/// <summary>A connected app's services against a running server: questions, folder lists and approvals (Phase 161).</summary>
public sealed class ConnectedAppTests : IClassFixture<SovrantWebAppFactory>, IDisposable
{
    private static readonly FolderRequest Question = new(FolderQuestion.UseFolder, "/work/a.txt", "/work", true, null, "Site", true, null);

    private readonly AskingPool _pool = new();
    private readonly WebApplicationFactory<Program> _server;

    public ConnectedAppTests(SovrantWebAppFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        Environment.SetEnvironmentVariable("SOVRANT_PORT", "0"); // Any free port; the other tests don't open one.
        _server = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IRuntimeSessionPool>(_pool)));
        _server.UseKestrel(0);
        _server.StartServer();
        _pool.Person = _server.Services.GetRequiredService<IToolConfirmationHandler>();
    }

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task AFolderQuestion_ReachesThePersonAndTheAnswerComesBack()
    {
        await using var app = await ConnectAsync();
        app.Person.Folder = new(FolderChoice.AllowAndKeep, "/work/site");
        _pool.Ask = async (person, ct) => (await person.RequestFolderAsync(Question, ct)).ToString();

        Assert.Equal(app.Person.Folder.ToString(), await app.SendAsync());
        Assert.Equal(Question, app.Person.AskedFolder);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APlan_ReachesThePersonAndTheChangedStepsComeBack(bool approved)
    {
        await using var app = await ConnectAsync();
        app.Person.Plan = new(approved, approved ? ["Read", "Fix it all"] : []);
        _pool.Ask = async (person, ct) =>
        {
            var answer = await person.RequestPlanAsync(new(["Read", "Fix"]), ct);
            return answer is null ? "nobody" : $"{answer.Approved}: {string.Join(", ", answer.Steps)}";
        };

        Assert.Equal(approved ? "True: Read, Fix it all" : "False: ", await app.SendAsync());
        Assert.Equal(["Read", "Fix"], app.Person.AskedPlan!.Steps);
        Assert.Equal("nobody", await _pool.Ask(_pool.Person!, default));
    }

    [Theory]
    [InlineData(ConfirmationDecision.Deny)]
    [InlineData(ConfirmationDecision.AllowOnce)]
    [InlineData(ConfirmationDecision.AllowForHour)]
    [InlineData(ConfirmationDecision.AlwaysAllow)]
    public async Task ACommandQuestion_CarriesItsChoicesAndTheDecision(ConfirmationDecision decision)
    {
        await using var app = await ConnectAsync();
        var options = new CommandApprovalOptions("npm test", null, "npm test");
        app.Person.Decision = decision;
        _pool.Ask = async (person, ct) => (await person.RequestCommandAsync("Bash", JsonSerializer.SerializeToElement(new { command = "npm test" }), options, ct)).ToString();

        Assert.Equal(decision.ToString(), await app.SendAsync());
        Assert.Equal(options, app.Person.AskedCommand);
    }

    [Fact]
    public async Task WithoutAPersonAtTheOtherEnd_TheAnswerIsNo()
    {
        await using var app = await ConnectAsync();
        app.Person.Decision = ConfirmationDecision.AllowOnce;
        _pool.Ask = async (person, ct) => (await person.RequestConfirmationAsync("Bash", default, ct)).ToString();

        // Outside a hub turn, as for REST calls and schedules.
        Assert.Equal("Deny", await _pool.Ask(_pool.Person!, default));
        Assert.Equal("AllowOnce", await app.SendAsync());
    }

    [Fact]
    public async Task StoppingTheTurn_TakesTheQuestionBack()
    {
        await using var app = await ConnectAsync();
        var withdrawn = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        app.Person.WhenAsked = async ct =>
        {
            await stop.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
        };
        _pool.Ask = async (person, _) =>
        {
            withdrawn.SetResult((await person.RequestFolderAsync(Question, CancellationToken.None)).ToString());
            return string.Empty;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => app.SendAsync(stop.Token));
        Assert.Equal(FolderAnswer.Declined.ToString(), await withdrawn.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task AnotherPersonsConversation_DoesNotExist()
    {
        await using var alice = await ConnectAsync();
        await using var bob = await ConnectAsync();
        _pool.Ask = (_, _) => Task.FromResult("ran");
        InsertSession("alices-chat", alice.UserId);

        Assert.Equal("ran", await alice.SendAsync(sessionId: "alices-chat"));
        Assert.Contains("not found", await bob.SendAsync(sessionId: "alices-chat"), StringComparison.Ordinal);
        await Assert.ThrowsAsync<HttpRequestException>(() => bob.Folders.GetForChatAsync(bob.UserId, "alices-chat"));
        Assert.NotNull(await bob.Folders.AddForChatAsync(bob.UserId, "alices-chat", "/work/x"));
    }

    [Fact]
    public async Task FolderLists_OnAServer_AreReadOnly_AndShowNamesOnly()
    {
        await using var app = await ConnectAsync();
        await GiveAsync(use => use.Everyone = new(["/work/two & more"], "/work/two & more"));
        var chat = $"chat-{Guid.NewGuid():N}";

        Assert.Contains("Only an admin", await app.Folders.AddAsync(FolderOwner.Person, app.UserId, "/work/one"), StringComparison.Ordinal);
        Assert.Contains("Only an admin", await app.Folders.AddForChatAsync(app.UserId, chat, "/work/three"), StringComparison.Ordinal);
        Assert.False(await app.Folders.CanEditAsync(FolderOwner.Person, app.UserId, app.UserId));

        var list = await app.Folders.GetForChatAsync(app.UserId, chat);
        Assert.Equal(["two & more"], list.Listed);
        Assert.Equal("two & more", list.SaveHere);
    }

    [Fact]
    public async Task ApprovalsAreTheSignedInPersons()
    {
        await using var app = await ConnectAsync();
        await _server.Services.GetRequiredService<IRememberedApprovalStore>()
            .AddAsync(app.UserId, null, RememberedApprovalKind.Command, "npm test", TimeSpan.FromHours(1));

        var approval = Assert.Single(await app.Approvals.ListAsync(app.UserId));
        await using (var other = await ConnectAsync())
        {
            Assert.Empty(await other.Approvals.ListAsync(app.UserId)); // The server goes by who is signed in.
            await other.Approvals.RevokeAsync(app.UserId, approval.Id);
        }

        Assert.Single(await app.Approvals.ListAsync(app.UserId));
        await app.Approvals.RevokeAsync(app.UserId, approval.Id);
        Assert.Empty(await app.Approvals.ListAsync(app.UserId));
    }

    [Fact]
    public async Task AProjectsList_IsReadByMembersAndChangedByNobody()
    {
        await using var lead = await ConnectAsync();
        await using var member = await ConnectAsync();
        await using var stranger = await ConnectAsync();
        var workspaces = _server.Services.GetRequiredService<IWorkspaceService>();
        var projects = _server.Services.GetRequiredService<IProjectService>();
        var workspace = await workspaces.CreateTeamWorkspaceAsync("Team", $"team-{Guid.NewGuid():N}", lead.UserId);
        await workspaces.AddMemberAsync(workspace.WorkspaceId, member.UserId, WorkspaceRole.Member);
        var project = await projects.CreateAsync(workspace.WorkspaceId, "Site", $"site-{Guid.NewGuid():N}", null, lead.UserId);
        var id = project.ProjectId;
        await GiveAsync(use => use.Projects[id] = new(["/work/site"]));

        Assert.Equal(["site"], (await member.Folders.GetAsync(FolderOwner.Project, id)).Listed);
        Assert.False(await lead.Folders.CanEditAsync(FolderOwner.Project, id, lead.UserId));
        Assert.Contains("Only an admin", await lead.Folders.AddAsync(FolderOwner.Project, id, "/work/mine"), StringComparison.Ordinal);

        await Assert.ThrowsAsync<HttpRequestException>(() => stranger.Folders.GetAsync(FolderOwner.Project, id));
        Assert.NotNull(await stranger.Folders.AddAsync(FolderOwner.Project, id, "/work/theirs"));
        Assert.Equal(["site"], (await lead.Folders.GetAsync(FolderOwner.Project, id)).Listed);
    }

    /// <summary>What an admin does in Governance: make /work a code folder and say who works in it.</summary>
    private async Task GiveAsync(Action<CodeFolderUse> grant)
    {
        var config = new GovernanceConfig { CodeFolderUse = new() };
        config.AllowedLocations.Add("/work");
        grant(config.CodeFolderUse);
        await config.SaveToStoreAsync(_server.Services.GetRequiredService<IWorkspaceSettingsStore>());
        _server.Services.GetRequiredService<LiveSettingsRegistry>().ReloadAll();
    }

    [Fact]
    public async Task ProjectsAndPeople_AreTheServers()
    {
        await using var app = await ConnectAsync();
        await using var stranger = await ConnectAsync();
        var personal = await app.Workspaces.GetPersonalAsync(app.UserId) ?? await CreatePersonalAsync(app.UserId);

        var project = await app.Projects.CreateAsync(personal.WorkspaceId, "Site & docs", $"site-{Guid.NewGuid():N}", null, app.UserId);
        Assert.Equal("Site & docs", (await app.Projects.GetAsync(project.ProjectId))!.Name);
        Assert.Contains(await app.Projects.ListVisibleAsync(personal.WorkspaceId, app.UserId), p => p.ProjectId == project.ProjectId);
        Assert.Equal((app.UserId, ProjectRole.Lead), Assert.Single((await app.Projects.ListMembersAsync(project.ProjectId)).Select(m => (m.UserId, m.Role))));
        Assert.Equal("Docs", (await app.Projects.UpdateAsync(project.ProjectId, name: "Docs"))!.Name);
        Assert.Equal(WorkspaceRole.Owner, await app.Workspaces.GetMemberRoleAsync(personal.WorkspaceId, app.UserId));

        Assert.Null(await stranger.Projects.GetAsync(project.ProjectId));
        Assert.False(await stranger.Projects.DeleteAsync(project.ProjectId));
        Assert.True(await app.Projects.DeleteAsync(project.ProjectId));
        Assert.Null(await app.Projects.GetAsync(project.ProjectId));
    }

    [Fact]
    public async Task Chats_AreListedRenamedAndReadThroughTheServer()
    {
        await using var admin = await ConnectAsync("admin");
        await using var app = await ConnectAsync();
        var (mine, theirs) = ($"chat-{Guid.NewGuid():N}", $"chat-{Guid.NewGuid():N}");
        InsertSession(mine, admin.UserId, new SessionEntry("1", DateTimeOffset.UtcNow, "user", "find the kestrel"));
        InsertSession(theirs, app.UserId, new SessionEntry("1", DateTimeOffset.UtcNow, "user", "find the kestrel"));

        await admin.Sessions.SetTitleAsync(mine, "Birds");
        await app.Sessions.SetTitleAsync(mine, "Not yours");

        // An admin may see everyone's, but the app's own list shows only their own.
        Assert.Equal((mine, "Birds", admin.UserId), Assert.Single((await admin.Sessions.ListWithTitlesAsync(admin.UserId)).Select(s => (s.SessionId, s.Title, s.OwnerUserId))));
        Assert.Contains(await admin.Sessions.ListWithTitlesAsync(), s => s.SessionId == theirs);
        Assert.Equal([mine], (await admin.Sessions.SearchAsync("kestrel", admin.UserId)).Select(s => s.SessionId));
        Assert.Equal("find the kestrel", Assert.Single(await admin.Sessions.LoadAsync(mine)).Content);
        Assert.Empty(await app.Sessions.LoadAsync(mine));
    }

    [Fact]
    public async Task TheAgentOfANewChat_IsTheServers()
    {
        await using var app = await ConnectAsync();
        await using var stranger = await ConnectAsync();
        var agent = _server.Services.GetRequiredService<AgentTemplateRegistry>().All.First().Name;
        var chat = $"chat-{Guid.NewGuid():N}";

        await app.Sessions.SetAgentNameAsync(chat, agent);
        InsertSession(chat, app.UserId, new SessionEntry("1", DateTimeOffset.UtcNow, "user", "hello"));

        Assert.Equal(agent, await app.Sessions.GetAgentNameAsync(chat));
        Assert.Null(await stranger.Sessions.GetAgentNameAsync(chat));
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.Sessions.SetAgentNameAsync($"chat-{Guid.NewGuid():N}", "nobody"));
        await Assert.ThrowsAsync<HttpRequestException>(() => stranger.Sessions.SetAgentNameAsync(chat, agent));

        // A conversation that has started keeps its agent.
        var other = _server.Services.GetRequiredService<AgentTemplateRegistry>().All.Last().Name;
        Assert.NotEqual(agent, other);
        await Assert.ThrowsAsync<HttpRequestException>(() => app.Sessions.SetAgentNameAsync(chat, other));
    }

    [Fact]
    public async Task ThePermissionMode_IsSentWhenItChanges()
    {
        await using var app = await ConnectAsync();
        _pool.Ask = (_, _) => Task.FromResult(string.Empty);
        var pooled = await app.Pool.GetOrCreateAsync($"chat-{Guid.NewGuid():N}", ownerUserId: app.UserId);

        async Task<PermissionMode?> SendWithAsync(PermissionMode? mode)
        {
            _pool.LastConfig = null;
            pooled.Config.PermissionMode = mode;
            await foreach (var _ in pooled.Runtime.RunTurnAsync("hello")) { }
            return _pool.LastConfig!.PermissionMode;
        }

        Assert.Null(await SendWithAsync(null));
        Assert.Equal(PermissionMode.AcceptEdits, await SendWithAsync(PermissionMode.AcceptEdits));
        Assert.Null(await SendWithAsync(PermissionMode.AcceptEdits)); // Unchanged, so the server keeps what it has.
        Assert.Equal(PermissionMode.Default, await SendWithAsync(PermissionMode.Default));
    }

    [Theory]
    [InlineData("user", PermissionMode.BypassPermissions, false)]
    [InlineData("user", PermissionMode.DontAsk, false)]
    [InlineData("user", PermissionMode.AcceptEdits, true)]
    [InlineData("admin", PermissionMode.BypassPermissions, true)]
    public async Task OnlyAnAdmin_TurnsOffApprovalPrompts(string role, PermissionMode mode, bool allowed)
    {
        _server.Services.GetRequiredService<MutableServerConfig>().PermissionMode = PermissionMode.Default;
        await using var app = await ConnectAsync(role);
        _pool.Ask = (_, _) => Task.FromResult("ran");
        var pooled = await app.Pool.GetOrCreateAsync($"chat-{Guid.NewGuid():N}", ownerUserId: app.UserId);
        pooled.Config.PermissionMode = mode;

        var reply = string.Empty;
        await foreach (var ev in pooled.Runtime.RunTurnAsync("hello"))
            reply += ev switch { RuntimeEvent.TextChunk t => t.Text, RuntimeEvent.RuntimeError e => e.Message, _ => string.Empty };

        Assert.Equal(allowed ? "ran" : "Only an admin can turn off approval prompts.", reply);
        Assert.Equal(allowed ? mode : null, _pool.LastConfig?.PermissionMode);
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private Task<Workspace> CreatePersonalAsync(string userId) =>
        _server.Services.GetRequiredService<IWorkspaceService>().CreatePersonalWorkspaceAsync(userId);

    private void InsertSession(string id, string owner, params SessionEntry[] entries)
    {
        // The test host keeps conversations in memory.
        ((FakeSessionStore)_server.Services.GetRequiredService<ISessionStore>()).Seed(id, owner, entries);
    }

    private async Task<App> ConnectAsync(string role = "user")
    {
        var user = await _server.Services.GetRequiredService<IUserService>().CreateAsync(role: role);
        var token = await _server.Services.GetRequiredService<ITokenService>().IssueAsync(user.UserId, "test");
        await SovrantWebAppFactory.PickModelAsync(_server.Services, user.UserId);
        var port = new Uri(_server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;

        var person = new ScriptedPerson();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IToolConfirmationHandler>(person);
        services.AddSovrantClient(new SovrantRemoteOptions { Url = $"http://127.0.0.1:{port}", ApiToken = token.Plaintext });
        return new App(services.BuildServiceProvider(), person, user.UserId);
    }

    private sealed class App(ServiceProvider services, ScriptedPerson person, string userId) : IAsyncDisposable
    {
        public ScriptedPerson Person => person;
        public string UserId => userId;
        public IFolderService Folders { get; } = services.GetRequiredService<IFolderService>();
        public IRememberedApprovalService Approvals { get; } = services.GetRequiredService<IRememberedApprovalService>();

        public IProjectService Projects { get; } = services.GetRequiredService<IProjectService>();
        public IWorkspaceService Workspaces { get; } = services.GetRequiredService<IWorkspaceService>();
        public ISessionStore Sessions { get; } = services.GetRequiredService<ISessionStore>();
        public IRuntimeSessionPool Pool { get; } = services.GetRequiredService<IRuntimeSessionPool>();

        /// <summary>Sends a message and returns the reply or the error.</summary>
        public async Task<string> SendAsync(CancellationToken ct = default, string? sessionId = null)
        {
            var pooled = await Pool.GetOrCreateAsync(sessionId ?? $"chat-{Guid.NewGuid():N}", ownerUserId: userId, ct: ct);
            var reply = string.Empty;
            await foreach (var ev in pooled.Runtime.RunTurnAsync("hello", ct))
                reply += ev switch { RuntimeEvent.TextChunk t => t.Text, RuntimeEvent.RuntimeError e => e.Message, _ => string.Empty };
            return reply;
        }

        public ValueTask DisposeAsync() => services.DisposeAsync();
    }

    private sealed class ScriptedPerson : IToolConfirmationHandler
    {
        public ConfirmationDecision Decision { get; set; }
        public FolderAnswer Folder { get; set; } = FolderAnswer.Declined;
        public Func<CancellationToken, Task>? WhenAsked { get; set; }
        public FolderRequest? AskedFolder { get; private set; }
        public CommandApprovalOptions? AskedCommand { get; private set; }
        public PlanAnswer Plan { get; set; } = PlanAnswer.Declined;
        public PlanRequest? AskedPlan { get; private set; }

        public Task<PlanAnswer?> RequestPlanAsync(PlanRequest request, CancellationToken ct)
        {
            AskedPlan = request;
            return Task.FromResult<PlanAnswer?>(Plan);
        }

        public Task<ConfirmationDecision> RequestConfirmationAsync(string toolName, JsonElement input, CancellationToken ct) => Task.FromResult(Decision);

        public Task<ConfirmationDecision> RequestCommandAsync(string toolName, JsonElement input, CommandApprovalOptions options, CancellationToken ct)
        {
            AskedCommand = options;
            return Task.FromResult(Decision);
        }

        public async Task<FolderAnswer> RequestFolderAsync(FolderRequest request, CancellationToken ct)
        {
            AskedFolder = request;
            if (WhenAsked is not null) await WhenAsked(ct);
            return Folder;
        }
    }

    /// <summary>A server whose every turn asks one question and replies with the answer.</summary>
    private sealed class AskingPool : IRuntimeSessionPool, IConversationRuntime
    {
        public IToolConfirmationHandler? Person { get; set; }
        public SessionConfig? LastConfig { get; set; }
        public Func<IToolConfirmationHandler, CancellationToken, Task<string>> Ask { get; set; } = (_, _) => Task.FromResult(string.Empty);

        public int ActiveCount => 0;
        public string SessionId => string.Empty;

        public Task<PooledSession> GetOrCreateAsync(string sessionId, ISmartRouter? scopedRouterOverride = null, string? ownerUserId = null,
            string? agentSystemPrompt = null, string? agentName = null, CancellationToken ct = default)
        {
            LastConfig = new SessionConfig { SessionId = sessionId, OwnerUserId = ownerUserId };
            return Task.FromResult(new PooledSession(this, new SemaphoreSlim(1, 1), LastConfig));
        }

        public async IAsyncEnumerable<RuntimeEvent> RunTurnAsync(string userMessage, [EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return new RuntimeEvent.TextChunk(await Ask(Person!, ct));
        }

        public Task InitializeSessionAsync(string? sessionId, string? ownerUserId = null, CancellationToken ct = default) => Task.CompletedTask;
        public void Reset() { }
        public void Evict(string sessionId, string? ownerUserId = null) { }
        public int EvictExpired(TimeSpan ttl, int maxSessions) => 0;
        public SessionConfig? TryGetConfig(string sessionId, string? ownerUserId = null) => null;
        public void BeginTurn(string sessionId, string? ownerUserId) { }
        public void EndTurn(string sessionId, string? ownerUserId) { }
        public IReadOnlyList<string> GetActiveTurnSessionIds() => [];
    }
}
