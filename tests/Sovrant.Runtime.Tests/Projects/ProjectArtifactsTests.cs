using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Tests.Projects;

/// <summary>Phase 149 — a project's files in the artifact store: counted, listed and deleted in one place for the delete warning and the delete itself.</summary>
public sealed class ProjectArtifactsTests : IAsyncDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"sovrant_pa149_{Guid.NewGuid():N}.db");
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"sovrant_pa149_art_{Guid.NewGuid():N}");
    private readonly SqliteStorageProvider _provider;
    private readonly IWorkspaceService _workspaces;
    private readonly IProjectService _projects;
    private readonly LocalArtifactStore _store;
    private readonly string _wsId;

    public ProjectArtifactsTests()
    {
        _provider = new SqliteStorageProvider(NullLogger<SqliteStorageProvider>.Instance, _dbPath);
        _provider.InitializeAsync().GetAwaiter().GetResult();
        var factory = (ISqliteConnectionFactory)_provider;
        _workspaces = new SqliteWorkspaceStore(factory);
        _projects = new SqliteProjectStore(factory, _workspaces);
        _store = new LocalArtifactStore(NullLogger<LocalArtifactStore>.Instance, _root);

        using (var connection = factory.CreateConnection())
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "INSERT OR IGNORE INTO users (user_id, role, status, created_at, updated_at) VALUES ('alex.morgan@example.com','user','active',strftime('%Y-%m-%dT%H:%M:%fZ','now'),strftime('%Y-%m-%dT%H:%M:%fZ','now'))";
            cmd.ExecuteNonQuery();
        }
        _wsId = _workspaces.CreateTeamWorkspaceAsync("Engineering", $"eng-{Guid.NewGuid():N}", "alex.morgan@example.com").GetAwaiter().GetResult().WorkspaceId;
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        foreach (var path in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* still held */ }
        try { Directory.Delete(_root, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
    }

    private async Task WriteAsync(ArtifactScope scope, string file)
    {
        var handle = await _store.CreateRunScopeAsync(scope with { RunId = $"run-{Guid.NewGuid():N}" });
        await _store.WriteAsync(handle, file, new MemoryStream("x"u8.ToArray()));
    }

    [Theory]
    [InlineData("report.docx", true)]
    [InlineData("MODEL.XLSX", true)]
    [InlineData("deck.pptx", true)]
    [InlineData("brief.pdf", true)]
    [InlineData("notes.md", false)]
    [InlineData("data.json", false)]
    public void IsDocument_MatchesOfficeAndPdfExtensions(string path, bool expected) =>
        Assert.Equal(expected, ProjectArtifacts.IsDocument(path));

    [Fact]
    public async Task Count_CountsEveryFileOnce_AndDocumentsAreASubset()
    {
        var project = await _projects.CreateAsync(_wsId, "Q3 launch", "q3");
        var scope = new ArtifactScope { WorkspaceId = _wsId, ProjectId = project.ProjectId };
        await WriteAsync(scope, "notes.md");
        await WriteAsync(scope, "plan.docx");
        await WriteAsync(scope, "model.xlsx");

        var counts = await ProjectArtifacts.CountAsync(_store, project, _workspaces);

        Assert.Equal(new ProjectArtifactCounts(3, 2), counts);
        Assert.Equal(3, (await ProjectArtifacts.ListAsync(_store, project, _workspaces)).Count);
    }

    [Fact]
    public async Task Count_FindsFilesWrittenUnderTheNamedDirectoryLayoutToo()
    {
        var project = await _projects.CreateAsync(_wsId, "Q3 launch", "q3-named");
        var ws = await _workspaces.GetAsync(_wsId);
        await WriteAsync(new ArtifactScope { WorkspaceId = _wsId, ProjectId = project.ProjectId }, "bare.md");
        await WriteAsync(new ArtifactScope { WorkspaceId = _wsId, ProjectId = project.ProjectId, WorkspaceName = ws!.Name, ProjectName = project.Name }, "named.md");

        Assert.Equal(2, (await ProjectArtifacts.CountAsync(_store, project, _workspaces)).Artifacts);
    }

    [Fact]
    public async Task Delete_RemovesEveryFile_BothLayouts_AndLeavesOtherProjectsAlone()
    {
        var doomed = await _projects.CreateAsync(_wsId, "Doomed", "doomed");
        var keep = await _projects.CreateAsync(_wsId, "Keep", "keep");
        var ws = await _workspaces.GetAsync(_wsId);
        await WriteAsync(new ArtifactScope { WorkspaceId = _wsId, ProjectId = doomed.ProjectId }, "a.md");
        await WriteAsync(new ArtifactScope { WorkspaceId = _wsId, ProjectId = doomed.ProjectId, WorkspaceName = ws!.Name, ProjectName = doomed.Name }, "b.docx");
        await WriteAsync(new ArtifactScope { WorkspaceId = _wsId, ProjectId = keep.ProjectId }, "keep.md");

        await ProjectArtifacts.DeleteAsync(_store, doomed, _workspaces);

        Assert.Equal(new ProjectArtifactCounts(0, 0), await ProjectArtifacts.CountAsync(_store, doomed, _workspaces));
        Assert.Equal(1, (await ProjectArtifacts.CountAsync(_store, keep, _workspaces)).Artifacts);
    }
}
