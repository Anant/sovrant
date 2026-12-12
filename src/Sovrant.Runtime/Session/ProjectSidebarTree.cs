namespace Sovrant.Runtime.Session;

/// <summary>A project as the sidebar shows it: visible to the person, with their own pin.</summary>
/// <param name="ProjectId">The project id.</param>
/// <param name="Name">The display name.</param>
/// <param name="IsPrivate">Only its members and workspace admins can open it.</param>
/// <param name="IsPinned">The person pinned it (pinned projects list first).</param>
public sealed record SidebarProject(string ProjectId, string Name, bool IsPrivate, bool IsPinned = false);

/// <summary>Which conversations the sidebar's Recent list shows (Phase 149).</summary>
public enum SidebarScopeKind
{
    /// <summary>Every conversation, in or out of a project, each tagged with its project.</summary>
    All,

    /// <summary>Only conversations in no project (also what Recent shows while a project is selected).</summary>
    None,

    /// <summary>A project is selected; Recent shows the "No project" bucket and the project is expanded in the tree.</summary>
    Project,
}

/// <summary>The sidebar's current selection: "All conversations", "No project", or one project.</summary>
public sealed record SidebarScope(SidebarScopeKind Kind, string? ProjectId = null)
{
    /// <summary>"All conversations".</summary>
    public static SidebarScope All { get; } = new(SidebarScopeKind.All);

    /// <summary>"No project".</summary>
    public static SidebarScope None { get; } = new(SidebarScopeKind.None);

    /// <summary>One project.</summary>
    public static SidebarScope Of(string projectId) => new(SidebarScopeKind.Project, projectId);

    /// <summary>The scope that clicking a row selects: its project, or "No project" for a conversation outside any project.</summary>
    public static SidebarScope For(string? projectId) => projectId is null ? None : Of(projectId);
}

/// <summary>One date section of the Recent list ("Today", "Yesterday", "Previous 7 days", "Older").</summary>
public sealed record RecentGroup(string Title, IReadOnlyList<SessionTreeRow> Rows);

/// <summary>
/// Phase 149 — builds the project-based sidebar from a person's projects, folders and conversations. Web and Desktop
/// both render these rows, so the tree logic lives here once. Folders sit inside projects and are the person's own;
/// a conversation whose project isn't in the list (hidden, archived or deleted) is shown under "No project" rather
/// than vanishing.
/// </summary>
public static class ProjectSidebarTree
{
    /// <summary>Conversations listed directly under one project (outside its folders) before the list is capped.</summary>
    public const int ProjectLevelLimit = 20;

    /// <summary>Conversations shown across all Recent groups.</summary>
    public const int RecentLimit = 30;

    /// <summary>
    /// The Projects section: pinned projects first, then the rest, each by name. An expanded project is followed by its
    /// folders (collapsed unless in <paramref name="expandedIds"/>) and then its conversations that aren't in a folder.
    /// Folder rows and conversations are indented one level deeper than their project row.
    /// </summary>
    public static IReadOnlyList<SessionTreeRow> ProjectRows(
        IReadOnlyList<SidebarProject> projects,
        IReadOnlyList<SessionFolder> folders,
        IReadOnlyList<SessionListItem> sessions,
        IReadOnlySet<string> expandedIds)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(expandedIds);

        var rows = new List<SessionTreeRow>();
        foreach (var project in projects.OrderByDescending(p => p.IsPinned).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            var projectFolders = SessionFolderRules.InProject(folders, project.ProjectId);
            var inProject = sessions.Where(s => string.Equals(s.ProjectId, project.ProjectId, StringComparison.Ordinal)).ToList();
            var expanded = expandedIds.Contains(project.ProjectId);

            rows.Add(new SessionTreeRow(SessionTreeRowKind.Project, project.ProjectId, project.Name, 0, null,
                Count: inProject.Count, IsExpanded: expanded, HasChildren: projectFolders.Count > 0 || inProject.Count > 0,
                ProjectId: project.ProjectId, IsPrivateProject: project.IsPrivate, IsPinned: project.IsPinned));
            if (!expanded)
                continue;

            rows.AddRange(SessionFolderTree.FolderRows(projectFolders, inProject, expandedIds, baseDepth: 1)
                .Select(r => r with { ProjectId = project.ProjectId }));

            var folderIds = projectFolders.Select(f => f.FolderId).ToHashSet(StringComparer.Ordinal);
            rows.AddRange(inProject
                .Where(s => s.FolderId is null || !folderIds.Contains(s.FolderId))
                .OrderByDescending(s => s.UpdatedAt)
                .Take(ProjectLevelLimit)
                .Select(s => SessionFolderTree.SessionRow(s, 1) with { ProjectId = project.ProjectId }));
        }
        return rows;
    }

    /// <summary>
    /// The Recent list, newest first, in date groups relative to <paramref name="now"/>. With <see cref="SidebarScopeKind.All"/>
    /// every conversation appears, tagged with its project; otherwise only conversations in no project do.
    /// </summary>
    public static IReadOnlyList<RecentGroup> RecentGroups(
        IReadOnlyList<SessionListItem> sessions,
        IReadOnlyList<SidebarProject> projects,
        SidebarScope scope,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(scope);

        var names = projects.ToDictionary(p => p.ProjectId, p => p.Name, StringComparer.Ordinal);
        var chosen = (scope.Kind == SidebarScopeKind.All ? sessions : sessions.Where(s => IsNoProject(s, names)))
            .OrderByDescending(s => s.UpdatedAt)
            .Take(RecentLimit)
            .ToList();

        var today = now.Date;
        var groups = new List<(int Order, string Title, List<SessionTreeRow> Rows)>();
        foreach (var s in chosen)
        {
            var (order, title) = Bucket(s.UpdatedAt.ToOffset(now.Offset).Date, today);
            var row = SessionFolderTree.SessionRow(s, 0) with { ProjectId = s.ProjectId is { } p && names.ContainsKey(p) ? p : null };
            if (scope.Kind == SidebarScopeKind.All && row.ProjectId is { } pid)
                row = row with { Meta = string.IsNullOrEmpty(row.Meta) ? names[pid] : $"{names[pid]} · {row.Meta}" };
            var group = groups.FirstOrDefault(g => g.Order == order);
            if (group.Rows is null)
            {
                group = (order, title, []);
                groups.Add(group);
            }
            group.Rows.Add(row);
        }
        return groups.OrderBy(g => g.Order).Select(g => new RecentGroup(g.Title, g.Rows)).ToList();
    }

    /// <summary>The Recent heading for a scope: "Recent" for all conversations, "No project" otherwise.</summary>
    public static string RecentTitle(SidebarScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return scope.Kind == SidebarScopeKind.All ? "Recent · all conversations" : "No project";
    }

    /// <summary>The label for a scope in a "New chat in …" tooltip.</summary>
    public static string ScopeLabel(SidebarScope scope, IReadOnlyList<SidebarProject> projects)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(projects);
        return scope.Kind switch
        {
            SidebarScopeKind.All => "All conversations",
            SidebarScopeKind.None => "No project",
            _ => projects.FirstOrDefault(p => p.ProjectId == scope.ProjectId)?.Name ?? "No project",
        };
    }

    /// <summary>Conversations whose project is missing from the visible list count as "No project" so they never disappear.</summary>
    private static bool IsNoProject(SessionListItem s, Dictionary<string, string> knownProjects) =>
        s.ProjectId is null || !knownProjects.ContainsKey(s.ProjectId);

    private static (int Order, string Title) Bucket(DateTime day, DateTime today)
    {
        var age = (today - day).Days;
        return age <= 0 ? (0, "Today")
            : age == 1 ? (1, "Yesterday")
            : age <= 7 ? (2, "Previous 7 days")
            : (3, "Older");
    }
}
