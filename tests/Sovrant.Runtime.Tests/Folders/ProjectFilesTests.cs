using System.IO.Compression;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Folders;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Storage;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Tests.Folders;

/// <summary>Looking at and downloading the files in a project's code folders (Phase 146 step 2), over real folders.</summary>
public sealed class ProjectFilesTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("sovrant-files-").FullName;
    private readonly SqliteStorageProvider _provider;
    private readonly GovernanceConfig _governance = new();
    private string _project = string.Empty;
    private ProjectFiles _files = null!;

    public ProjectFilesTests() =>
        _provider = new(NullLogger<SqliteStorageProvider>.Instance, Path.Combine(_root, "test.db"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Code => In("code");

    private string In(string relative) => Path.Combine(_root, relative).Replace('\\', '/');

    private void Put(string relative, string text = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(In(relative))!);
        File.WriteAllText(In(relative), text);
    }

    public async ValueTask InitializeAsync()
    {
        await _provider.InitializeAsync();
        using (var connection = _provider.CreateConnection())
        {
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO users (user_id, role, status, created_at, updated_at) VALUES ('lead', 'user', 'active', '2026-01-01', '2026-01-01')";
            command.ExecuteNonQuery();
        }

        var workspaces = new SqliteWorkspaceStore(_provider);
        var workspace = await workspaces.CreateTeamWorkspaceAsync("Team", "team", "lead");
        var projects = new SqliteProjectStore(_provider, workspaces);
        _project = (await projects.CreateAsync(workspace.WorkspaceId, "Site", "site", creatorUserId: "lead")).ProjectId;

        Put("code/Program.cs", "hello");
        Put("code/src/a.txt", "a");
        Put("code/.env", "secret");
        Put("code/.git/config");
        Put("outside/private.txt", "private");

        var settings = LiveSettings.Static(_governance);
        var folders = new FolderService(projects, new SqliteUserPreferenceStore(_provider), new SqliteRememberedApprovalStore(_provider),
            new SqliteSessionStore(_provider), settings);
        Assert.Null(await folders.AddAsync(FolderOwner.Project, _project, Code, Ct));
        _files = new(folders, settings);
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    private async Task<string[]> NamesAsync(string? path = null) =>
        [.. (await _files.ListAsync(_project, null, path, Ct))!.Entries.Select(e => e.Name)];

    [Fact]
    public async Task AListing_HasFoldersFirst_AndNothingHidden()
    {
        var listing = (await _files.ListAsync(_project, null, null, Ct))!;

        Assert.Equal(Code, listing.Folder);
        Assert.Equal(["src", "Program.cs"], listing.Entries.Select(e => e.Name));
        Assert.Equal(1, listing.Entries[0].Items);
        Assert.Equal(5, listing.Entries[1].Size);
    }

    [Theory]
    [InlineData(".env")]
    [InlineData(".git/config")]
    [InlineData("../outside/private.txt")]
    [InlineData("src/../../outside/private.txt")]
    [InlineData("missing.txt")]
    public async Task AHiddenFile_OrOneOutside_CannotBeOpened(string path) =>
        Assert.Null(await _files.OpenAsync(_project, Code, path, Ct));

    [Fact]
    public async Task AFolderThatIsNotTheProjects_DoesNotExist()
    {
        Assert.Null(await _files.ListAsync(_project, In("outside"), null, Ct));
        Assert.Null(await _files.OpenAsync(_project, In("outside"), "private.txt", Ct));
        Assert.Null(await _files.ZipAsync(_project, In("outside"), null, Ct));
    }

    [Fact]
    public async Task ALinkOutOfTheFolder_OrToAHiddenFile_IsNotFollowed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs a Windows privilege.");
        File.CreateSymbolicLink(In("code/out.txt"), In("outside/private.txt"));
        Directory.CreateSymbolicLink(In("code/outdir"), In("outside"));
        File.CreateSymbolicLink(In("code/env.txt"), In("code/.env"));

        Assert.Equal(["src", "Program.cs"], await NamesAsync());
        Assert.Null(await _files.OpenAsync(_project, Code, "out.txt", Ct));
        Assert.Null(await _files.OpenAsync(_project, Code, "outdir/private.txt", Ct));
        Assert.Null(await _files.OpenAsync(_project, Code, "env.txt", Ct));
    }

    [Fact]
    public async Task ABlockedFolder_IsNotShown()
    {
        _governance.AllowedLocations.Add(Code + "/**");
        _governance.BlockedLocations.Add(Code + "/src");

        // A new service: the limit is read from the settings as they are now.
        Assert.Equal(["Program.cs"], await NamesAsync());
        Assert.Null(await _files.OpenAsync(_project, Code, "src/a.txt", Ct));
    }

    [Fact]
    public async Task AZip_HoldsWhatTheListingShows()
    {
        await using var content = (await _files.ZipAsync(_project, Code, null, Ct))!;
        using var zip = new ZipArchive(content, ZipArchiveMode.Read);

        Assert.Equal(["Program.cs", "src/a.txt"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
    }
}
