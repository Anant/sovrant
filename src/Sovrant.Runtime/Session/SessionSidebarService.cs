using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Projects;

namespace Sovrant.Runtime.Session;

/// <summary>Everything a conversation sidebar needs for one render.</summary>
public sealed record SessionSidebarSnapshot(
    IReadOnlyList<SessionFolder> Folders,
    IReadOnlyList<SessionListItem> Sessions,
    IReadOnlyList<SidebarProject>? Projects = null)
{
    /// <summary>The projects the person can open in the loaded workspace (Phase 149); empty when no workspace was given.</summary>
    public IReadOnlyList<SidebarProject> VisibleProjects => Projects ?? [];
}

/// <summary>
/// Phase 133 — loads and edits the conversation sidebar for Web and Desktop, in
/// embedded and remote mode alike. Built straight from whichever stores the host
/// registered (<see cref="From"/>), so it works whether or not the full runtime is
/// in-process. Which folders are expanded is a per-user preference stored in the
/// DB (<see cref="ExpandedFoldersKey"/>), not on disk.
/// </summary>
public sealed class SessionSidebarService
{
    /// <summary><c>user_preferences</c> key holding a JSON array of expanded folder ids.</summary>
    public const string ExpandedFoldersKey = "sidebar.expanded_folders";

    /// <summary><c>user_preferences</c> key holding a JSON array of the project ids the person pinned (Phase 149).</summary>
    public const string PinnedProjectsKey = "sidebar.pinned_projects";

    private readonly ISessionStore _sessions;
    private readonly ISessionFolderStore _folders;
    private readonly ISessionLinkResolver _links;
    private readonly IUserPreferenceStore? _prefs;
    private readonly IProjectService? _projects;

    public SessionSidebarService(
        ISessionStore sessions, ISessionFolderStore folders, ISessionLinkResolver links, IUserPreferenceStore? prefs = null,
        IProjectService? projects = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(links);
        _sessions = sessions;
        _folders = folders;
        _links = links;
        _prefs = prefs;
        _projects = projects;
    }

    /// <summary>Builds the service from a host's container; the preference store is optional.</summary>
    public static SessionSidebarService From(IServiceProvider services) => new(
        services.GetRequiredService<ISessionStore>(),
        services.GetRequiredService<ISessionFolderStore>(),
        services.GetRequiredService<ISessionLinkResolver>(),
        services.GetService<IUserPreferenceStore>(),
        services.GetService<IProjectService>());

    /// <summary>
    /// The user's folders and visible conversations, labelled and titled, plus (Phase 149) the projects they can open in
    /// <paramref name="workspaceId"/>, with their pins. Private projects the person isn't on are not included.
    /// </summary>
    public async Task<SessionSidebarSnapshot> LoadAsync(string ownerUserId, string workspaceId, CancellationToken ct = default)
    {
        var snapshot = await LoadAsync(ownerUserId, ct).ConfigureAwait(false);
        if (_projects is null || string.IsNullOrEmpty(workspaceId))
            return snapshot;

        var pinned = await LoadPinnedAsync(ownerUserId, ct).ConfigureAwait(false);
        var visible = await _projects.ListVisibleAsync(workspaceId, ownerUserId, includeArchived: false, ct).ConfigureAwait(false);
        var projects = visible
            .Select(p => new SidebarProject(p.ProjectId, p.Name, p.Visibility == ProjectVisibility.Private, pinned.Contains(p.ProjectId)))
            .ToList();
        return snapshot with { Projects = projects };
    }

    /// <summary>The user's folders and visible conversations, labelled and titled.</summary>
    public async Task<SessionSidebarSnapshot> LoadAsync(string ownerUserId, CancellationToken ct = default)
    {
        var folders = await _folders.ListAsync(ownerUserId, ct).ConfigureAwait(false);
        var listed = await _sessions.ListWithTitlesAsync(ownerUserId, ct).ConfigureAwait(false);
        var visible = listed.Where(s => !SessionLabels.IsSystemSession(s.SessionId)).ToList();
        var labelled = visible.Any(s => s.Labels is null)
            ? await _links.WithLabelsAsync(visible, ct).ConfigureAwait(false)
            : visible;
        var titled = await SessionFolderTree.WithFallbackTitlesAsync(_sessions, labelled, ownerUserId, ct: ct).ConfigureAwait(false);
        return new SessionSidebarSnapshot(folders, titled);
    }

    public Task<SessionFolder> CreateFolderAsync(string ownerUserId, string name, string? parentFolderId, CancellationToken ct = default) =>
        _folders.CreateAsync(ownerUserId, name, parentFolderId, ct);

    /// <summary>Creates a folder inside a project (<c>null</c> = "No project"). Names are unique per project.</summary>
    public Task<SessionFolder> CreateFolderInProjectAsync(string ownerUserId, string name, string? parentFolderId, string? projectId, CancellationToken ct = default) =>
        _folders.CreateInProjectAsync(ownerUserId, name, parentFolderId, projectId, ct);

    public Task<SessionFolder> RenameFolderAsync(string ownerUserId, string folderId, string name, CancellationToken ct = default) =>
        _folders.RenameAsync(ownerUserId, folderId, name, ct);

    public Task<SessionFolder> MoveFolderAsync(string ownerUserId, string folderId, string? newParentFolderId, CancellationToken ct = default) =>
        _folders.MoveAsync(ownerUserId, folderId, newParentFolderId, ct);

    public Task<bool> DeleteFolderAsync(string ownerUserId, string folderId, CancellationToken ct = default) =>
        _folders.DeleteAsync(ownerUserId, folderId, ct);

    public Task<bool> MoveSessionAsync(string ownerUserId, string sessionId, string? folderId, CancellationToken ct = default) =>
        _folders.MoveSessionAsync(ownerUserId, sessionId, folderId, ct);

    /// <summary>The user's expanded folders; empty when nothing is saved or no preference store exists.</summary>
    public async Task<HashSet<string>> LoadExpandedAsync(string ownerUserId, CancellationToken ct = default)
    {
        if (_prefs is null)
            return new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var json = await _prefs.GetAsync(ownerUserId, ExpandedFoldersKey, ct).ConfigureAwait(false);
            var ids = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<string[]>(json);
            return new HashSet<string>(ids ?? [], StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>The project ids the user pinned; empty when nothing is saved or no preference store exists.</summary>
    public async Task<HashSet<string>> LoadPinnedAsync(string ownerUserId, CancellationToken ct = default)
    {
        if (_prefs is null)
            return new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var json = await _prefs.GetAsync(ownerUserId, PinnedProjectsKey, ct).ConfigureAwait(false);
            var ids = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<string[]>(json);
            return new HashSet<string>(ids ?? [], StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>Pins or unpins a project for the user. No-op without a preference store.</summary>
    public async Task SetPinnedAsync(string ownerUserId, string projectId, bool pinned, CancellationToken ct = default)
    {
        if (_prefs is null)
            return;
        var ids = await LoadPinnedAsync(ownerUserId, ct).ConfigureAwait(false);
        if (pinned ? !ids.Add(projectId) : !ids.Remove(projectId))
            return;
        await _prefs.SetAsync(ownerUserId, PinnedProjectsKey,
            JsonSerializer.Serialize(ids.Order(StringComparer.Ordinal).ToArray()), ct).ConfigureAwait(false);
    }

    /// <summary>Saves which folders are expanded. No-op without a preference store.</summary>
    public Task SaveExpandedAsync(string ownerUserId, IEnumerable<string> expandedFolderIds, CancellationToken ct = default) =>
        _prefs is null
            ? Task.CompletedTask
            : _prefs.SetAsync(ownerUserId, ExpandedFoldersKey,
                JsonSerializer.Serialize(expandedFolderIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()), ct);
}
