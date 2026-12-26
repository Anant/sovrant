using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Library;

/// <summary>Phase 169 - the workspace Library a person is looking at, and the projects they can open in it.</summary>
public sealed record LibraryPlace(LibraryViewer Viewer, string WorkspaceName, IReadOnlyList<Project> Projects)
{
    public string ProjectName(string? projectId) =>
        Projects.FirstOrDefault(p => p.ProjectId == projectId)?.Name ?? "A project";

    public IReadOnlyList<Project> AddableProjects =>
        Projects.Where(p => LibraryAccess.CanAdd(Viewer, LibraryScope.Project, p.ProjectId)).ToList();

    /// <summary>"Just me", the project's name or "Team", as a card shows it.</summary>
    public string Who(LibraryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Scope switch
        {
            LibraryScope.Team => "Team",
            LibraryScope.Project => ProjectName(item.ProjectId),
            _ => "Just me",
        };
    }

    /// <summary>The place for the person's current workspace, or null when they aren't a member of it.</summary>
    public static async Task<LibraryPlace?> LoadAsync(ILibraryService library, IWorkspaceService workspaces,
        IProjectService projects, string userId, string workspaceId)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(workspaces);
        ArgumentNullException.ThrowIfNull(projects);
        if (string.IsNullOrEmpty(userId))
            return null;
        if (string.IsNullOrEmpty(workspaceId))
            workspaceId = WorkspaceIdentity.DefaultPersonalFor(userId);
        if (await library.ViewerAsync(userId, workspaceId).ConfigureAwait(false) is not { } viewer)
            return null;

        var workspace = await workspaces.GetAsync(workspaceId).ConfigureAwait(false);
        IReadOnlyList<Project> visible;
        try
        {
            visible = await projects.ListVisibleAsync(workspaceId, userId).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            visible = [];
        }
        return new LibraryPlace(viewer, workspace?.Name ?? "Personal", visible);
    }
}
