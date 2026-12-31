using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Tools;
using Sovrant.Runtime.Workspaces;
using static Sovrant.Runtime.Tests.Conversation.ToolCountCapTests;

namespace Sovrant.Runtime.Tests.Conversation;

/// <summary>Which workspace and project the tools that keep files may be pointed at by a model.</summary>
public sealed class ArtifactScopeTests : IAsyncLifetime
{
    private const string Lead = "lead";
    private const string Member = "member";

    private readonly string _root = Directory.CreateTempSubdirectory("sovrant-scope-").FullName;
    private readonly SqliteStorageProvider _provider;
    private readonly SqliteWorkspaceStore _workspaces;
    private readonly SqliteProjectStore _projects;
    private string _workspace = string.Empty;
    private string _hidden = string.Empty;
    private string _shared = string.Empty;

    public ArtifactScopeTests()
    {
        _provider = new(NullLogger<SqliteStorageProvider>.Instance, Path.Combine(_root, "test.db"));
        _workspaces = new SqliteWorkspaceStore(_provider);
        _projects = new SqliteProjectStore(_provider, _workspaces);
    }

    public async ValueTask InitializeAsync()
    {
        await _provider.InitializeAsync();
        using (var conn = _provider.CreateConnection())
        {
            foreach (var user in new[] { Lead, Member })
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "INSERT INTO users (user_id, role, status, created_at, updated_at) VALUES ($id, 'user', 'active', '2026-01-01', '2026-01-01')";
                cmd.Parameters.AddWithValue("$id", user);
                cmd.ExecuteNonQuery();
            }
        }

        _workspace = (await _workspaces.CreateTeamWorkspaceAsync("Team", "team", Lead)).WorkspaceId;
        await _workspaces.AddMemberAsync(_workspace, Member, WorkspaceRole.Member);
        _hidden = (await _projects.CreateAsync(_workspace, "Hidden", "hidden", creatorUserId: Lead, visibility: ProjectVisibility.Private)).ProjectId;
        _shared = (await _projects.CreateAsync(_workspace, "Shared", "shared", creatorUserId: Lead, visibility: ProjectVisibility.Team)).ProjectId;
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    private async Task<(string? Workspace, string? Project)> Ask(string user, string tool, string project)
    {
        var runtime = new ConversationRuntime(
            router: new FakeRouter(),
            toolExecutor: new StubToolExecutor(),
            toolRegistry: new InMemoryToolRegistry(),
            sessionStore: new InMemorySessionStore(),
            config: new SovrantConfig(),
            logger: NullLogger<ConversationRuntime>.Instance,
            workspaceService: _workspaces,
            projects: _projects);
        using var _ = SessionContext.Push(new SessionConfig { OwnerUserId = user });
        var input = JsonSerializer.SerializeToElement(new { workspace_id = _workspace, project_id = project, run_id = "" });
        var result = await runtime.AugmentScopeIfNeededAsync(tool, input, CancellationToken.None);
        return (result.GetProperty("workspace_id").GetString(), result.GetProperty("project_id").GetString());
    }

    [Theory]
    [InlineData("Artifact")]
    [InlineData("CodeValidate")]
    [InlineData("DocumentPackage")]
    public async Task A_private_project_is_only_for_those_who_can_open_it(string tool)
    {
        Assert.Equal((_workspace, "default-project"), await Ask(Member, tool, _hidden));
        Assert.Equal((_workspace, _hidden), await Ask(Lead, tool, _hidden));
        Assert.Equal((_workspace, _shared), await Ask(Member, tool, _shared));
    }

    [Fact]
    public async Task A_project_that_is_not_in_the_workspace_is_not_used()
    {
        Assert.Equal((_workspace, "default-project"), await Ask(Lead, "Artifact", "proj-made-up"));
    }
}
