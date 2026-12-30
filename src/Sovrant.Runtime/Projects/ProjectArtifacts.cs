using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Projects;

/// <summary>What a project's artifact store holds: every file, and how many of them are generated documents.</summary>
public sealed record ProjectArtifactCounts(int Artifacts, int Documents);

/// <summary>
/// Phase 149 — the project's files in the artifact store. A generated document is an artifact with an office or PDF extension,
/// so "documents" is a subset of "artifacts", not a separate store. Shared by the server's delete route and the Web project page,
/// so the delete warning and the delete itself always agree.
/// </summary>
public static class ProjectArtifacts
{
    private static readonly string[] DocumentExtensions = [".docx", ".xlsx", ".pptx", ".pdf"];

    /// <summary>True when <paramref name="relativePath"/> is a generated document (.docx, .xlsx, .pptx, .pdf).</summary>
    public static bool IsDocument(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        return DocumentExtensions.Any(e => relativePath.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The artifact scopes a project's files can live under. Older runs may have been written with the bare ids, newer ones with the
    /// workspace and project names in the directory name, so both layouts are checked.
    /// </summary>
    public static async Task<IReadOnlyList<ArtifactScope>> ScopesAsync(Project project, IWorkspaceService workspaces, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(workspaces);
        var ws = await workspaces.GetAsync(project.WorkspaceId, ct).ConfigureAwait(false);
        var bare = new ArtifactScope { WorkspaceId = project.WorkspaceId, ProjectId = project.ProjectId };
        var named = bare with { WorkspaceName = ws?.Name, ProjectName = project.Name };
        return named == bare ? [bare] : [bare, named];
    }

    /// <summary>
    /// Every saved artifact file in <paramref name="visible"/> workspaces and the projects <paramref name="userId"/>
    /// can open in them, as the Artifacts page lists them.
    /// </summary>
    public static async Task<IReadOnlyList<ListedArtifact>> ListAsync(
        IArtifactStore store, IWorkspaceService workspaces, IProjectService projects,
        IEnumerable<Workspace> visible, string userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(workspaces);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(visible);
        var listed = new List<ListedArtifact>();
        foreach (var workspace in visible)
        {
            // A run's folder is named with the bare ids or with the ids and names, depending on what saved it,
            // so both are listed (as the project page does). Then each project the person can open.
            var bare = new ArtifactScope { WorkspaceId = workspace.WorkspaceId };
            var scopes = new List<(ArtifactScope Scope, string? Project)> { (bare, null), (bare with { WorkspaceName = workspace.Name }, null) };
            try
            {
                foreach (var project in await projects.ListVisibleAsync(workspace.WorkspaceId, userId, includeArchived: true, ct: ct).ConfigureAwait(false))
                {
                    foreach (var scope in await ScopesAsync(project, workspaces, ct).ConfigureAwait(false))
                        scopes.Add((scope, project.Name));
                }
            }
            catch (NotSupportedException)
            {
                // This storage has no projects.
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (scope, projectName) in scopes)
            {
                await foreach (var entry in store.ListAsync(scope, ct).ConfigureAwait(false))
                {
                    if (seen.Add($"{scope.ProjectId}/{entry.RelativePath}") && !string.IsNullOrEmpty(entry.RunId))
                        listed.Add(new(scope, projectName, entry));
                }
            }
        }

        return listed;
    }

    /// <summary>The project's artifacts and documents, each file counted once even when both layouts list it.</summary>
    public static async Task<ProjectArtifactCounts> CountAsync(IArtifactStore store, Project project, IWorkspaceService workspaces, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var documents = 0;
        foreach (var scope in await ScopesAsync(project, workspaces, ct).ConfigureAwait(false))
        {
            await foreach (var entry in store.ListAsync(scope, ct).ConfigureAwait(false))
            {
                if (seen.Add(entry.RelativePath) && IsDocument(entry.RelativePath))
                    documents++;
            }
        }
        return new ProjectArtifactCounts(seen.Count, documents);
    }

    /// <summary>The project's files, newest first, once each, with the scope they were found under (needed to read or delete one).</summary>
    public static async Task<IReadOnlyList<(ArtifactScope Scope, ArtifactEntry Entry)>> ListAsync(
        IArtifactStore store, Project project, IWorkspaceService workspaces, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<(ArtifactScope, ArtifactEntry)>();
        foreach (var scope in await ScopesAsync(project, workspaces, ct).ConfigureAwait(false))
        {
            await foreach (var entry in store.ListAsync(scope, ct).ConfigureAwait(false))
            {
                if (seen.Add(entry.RelativePath))
                    items.Add((scope, entry));
            }
        }
        return items.OrderByDescending(i => i.Item2.LastModified).ToList();
    }

    /// <summary>Deletes every file the project has in the artifact store (both directory layouts).</summary>
    public static async Task DeleteAsync(IArtifactStore store, Project project, IWorkspaceService workspaces, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        foreach (var scope in await ScopesAsync(project, workspaces, ct).ConfigureAwait(false))
            await store.DeleteAsync(scope, ct).ConfigureAwait(false);
    }
}

/// <summary>A saved file, the scope it was listed under and the project's name, when it is in one.</summary>
public sealed record ListedArtifact(ArtifactScope Scope, string? ProjectName, ArtifactEntry Entry);
