using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Web.Services;

/// <summary>
/// Phase 169 - reads the file behind an artifact's address, for Add to Library. Checks what the download route checks:
/// the person is in the workspace, and the path stays inside the run's folder.
/// </summary>
internal static class ArtifactFiles
{
    public static string UrlFor(ArtifactScope scope, string runId, string relativePath) =>
        $"/artifacts/{Uri.EscapeDataString(scope.WorkspaceId)}/{Uri.EscapeDataString(scope.ProjectId)}/{Uri.EscapeDataString(runId)}/" +
        string.Join('/', relativePath.Split('/', '\\').Select(Uri.EscapeDataString));

    public static async Task<byte[]?> ReadAsync(string url, IArtifactStore store, IWorkspaceService workspaces,
        string userId, bool isAdmin, long maxBytes)
    {
        if (store is not LocalArtifactStore local || !url.StartsWith("/artifacts/", StringComparison.Ordinal))
            return null;

        var parts = url["/artifacts/".Length..].Split('/').Select(Uri.UnescapeDataString).ToList();
        // The store's own addresses name the folders: {ws}/projects/{project}/artifacts/{run}/{file}.
        if (parts.Count >= 6 && parts[1] == "projects" && parts[3] == "artifacts")
        {
            parts.RemoveAt(3);
            parts.RemoveAt(1);
        }
        if (parts.Count < 4 || parts.Any(p => p is "" or "." or "..") || !parts.Take(3).All(LocalArtifactStore.IsValidScopeSegment))
            return null;

        var workspaceId = parts[0].Split("__")[0];
        if (!isAdmin && !await workspaces.IsMemberAsync(workspaceId, userId))
            return null;

        var root = Path.GetFullPath(local.Root);
        if (Program.FindRunDir(root, parts[0], parts[1], parts[2]) is not { } runDir)
            return null;
        var full = Path.GetFullPath(Path.Combine([runDir, .. parts.Skip(3)]));
        if (!Sovrant.Runtime.Config.PathGuard.IsUnder(runDir, full) || !File.Exists(full) || new FileInfo(full).Length > maxBytes)
            return null;
        return await File.ReadAllBytesAsync(full);
    }
}
