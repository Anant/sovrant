using Sovrant.Runtime.Session;

namespace Sovrant.Runtime.Projects;

/// <summary>
/// Phase 149 — moves a person's conversation into a project (and optionally one of their folders in it), enforcing the
/// access rules the UI relies on: the person must be able to open the destination, a folder must belong to the destination
/// project, and a move that would let more people read the conversation needs an explicit confirmation. A move never
/// changes the conversation's own Private flag; making it Private is a separate, explicit choice.
/// </summary>
public interface IProjectConversationMover
{
    /// <summary>What a move would change, so the dialog can ask first. Returns <see cref="MoveImpact.None"/> when nobody gains access.</summary>
    /// <exception cref="ProjectException">NotFound when the conversation isn't the person's; NoAccess for a project they can't open.</exception>
    Task<MoveImpact> AssessAsync(string userId, string sessionId, string? toProjectId, CancellationToken ct = default);

    /// <summary>
    /// Moves the conversation. Throws <see cref="ProjectError.ConfirmationRequired"/> when the move widens access and
    /// <paramref name="confirmWidening"/> is false. <paramref name="makePrivate"/> sets the conversation Private in the same call
    /// (the "Move and make it Private" choice); otherwise its flag is left alone.
    /// </summary>
    /// <exception cref="ProjectException">NotFound, NoAccess, ConfirmationRequired.</exception>
    /// <exception cref="SessionFolderException">NotFound or WrongProject for the folder.</exception>
    Task MoveAsync(string userId, string sessionId, string? toProjectId, string? toFolderId, bool confirmWidening = false, bool makePrivate = false, CancellationToken ct = default);
}

/// <summary>Default <see cref="IProjectConversationMover"/>, over the project, folder and session stores.</summary>
public sealed class ProjectConversationMover(
    IProjectService projects, ISessionFolderStore folders, ISessionStore sessions) : IProjectConversationMover
{
    private const bool DefaultPrivate = true; // new conversations are Private (Phase 98/99); a row with no flag is treated that way

    public async Task<MoveImpact> AssessAsync(string userId, string sessionId, string? toProjectId, CancellationToken ct = default)
    {
        var (from, to, isPrivate) = await LoadAsync(userId, sessionId, toProjectId, ct).ConfigureAwait(false);
        return ProjectAccessRules.AssessMove(from, to, isPrivate);
    }

    public async Task MoveAsync(string userId, string sessionId, string? toProjectId, string? toFolderId, bool confirmWidening = false, bool makePrivate = false, CancellationToken ct = default)
    {
        var (from, to, isPrivate) = await LoadAsync(userId, sessionId, toProjectId, ct).ConfigureAwait(false);

        // Making it Private first means the move can't widen anything, so no confirmation is needed.
        var impact = ProjectAccessRules.AssessMove(from, to, isPrivate || makePrivate);
        if (impact.WidensAccess && !confirmWidening)
            throw new ProjectException(ProjectError.ConfirmationRequired);

        if (!await folders.MoveConversationAsync(userId, sessionId, toProjectId, toFolderId, ct).ConfigureAwait(false))
            throw new ProjectException(ProjectError.NotFound);
        if (makePrivate && !isPrivate)
            await sessions.UpdatePrivacyAsync(sessionId, userId, true, ct).ConfigureAwait(false);
    }

    private async Task<(ProjectAudience From, ProjectAudience To, bool IsPrivate)> LoadAsync(string userId, string sessionId, string? toProjectId, CancellationToken ct)
    {
        // Only the author can move a conversation; anyone else gets the same answer as for one that doesn't exist.
        if (!string.Equals(await sessions.GetOwnerAsync(sessionId, ct).ConfigureAwait(false), userId, StringComparison.Ordinal))
            throw new ProjectException(ProjectError.NotFound);

        var fromProjectId = await sessions.GetProjectIdAsync(sessionId, ct).ConfigureAwait(false);
        var isPrivate = await sessions.GetIsPrivateAsync(sessionId, ct).ConfigureAwait(false) ?? DefaultPrivate;
        var from = await AudienceAsync(fromProjectId, userId, requireAccess: false, ct).ConfigureAwait(false);
        var to = await AudienceAsync(toProjectId, userId, requireAccess: true, ct).ConfigureAwait(false);
        return (from, to, isPrivate);
    }

    private async Task<ProjectAudience> AudienceAsync(string? projectId, string userId, bool requireAccess, CancellationToken ct)
    {
        if (projectId is null)
            return ProjectAudience.Everyone;

        var project = await projects.GetAsync(projectId, ct).ConfigureAwait(false);
        if (project is null)
            return requireAccess ? throw new ProjectException(ProjectError.NotFound) : ProjectAudience.Everyone;
        if (requireAccess && !await projects.HasAccessAsync(projectId, userId, ct).ConfigureAwait(false))
            throw new ProjectException(ProjectError.NoAccess);

        var members = project.Visibility == ProjectVisibility.Private
            ? await projects.ListMembersAsync(projectId, ct).ConfigureAwait(false)
            : [];
        return ProjectAudience.Of(project, members);
    }
}
