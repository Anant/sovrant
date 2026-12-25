using System.Text.Json.Serialization;

namespace Sovrant.Runtime.Folders;

/// <summary>The code folders an admin gave to one project or person on a shared server (Phase 167).</summary>
/// <param name="Folders">The folders, each a code folder or a folder inside one.</param>
/// <param name="NewFiles">Which of them new files go to, or null to keep new files with the task.</param>
public sealed record CodeFolderGrant(
    [property: JsonPropertyName("folders")] IReadOnlyList<string> Folders,
    [property: JsonPropertyName("new_files")] string? NewFiles = null);

/// <summary>
/// Who works in which code folder on a shared server (Phase 167). Only an admin changes it, in Governance;
/// it is stored with the governance settings, so no project or personal setting can reach it.
/// </summary>
public sealed class CodeFolderUse
{
    /// <summary>By project id.</summary>
    [JsonPropertyName("projects")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public IDictionary<string, CodeFolderGrant> Projects { get; } = new Dictionary<string, CodeFolderGrant>(StringComparer.Ordinal);

    /// <summary>For everyone's chats outside a project.</summary>
    [JsonPropertyName("everyone")]
    public CodeFolderGrant? Everyone { get; set; }

    /// <summary>For one person's chats outside a project, by user id. Adds to <see cref="Everyone"/>.</summary>
    [JsonPropertyName("people")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public IDictionary<string, CodeFolderGrant> People { get; } = new Dictionary<string, CodeFolderGrant>(StringComparer.Ordinal);

    /// <summary>What applies in a project's chats, or in a person's chats outside one.</summary>
    public CodeFolderGrant For(string? projectId, string? userId)
    {
        if (!string.IsNullOrEmpty(projectId))
            return Projects.TryGetValue(projectId, out var project) ? project : new([]);

        var own = !string.IsNullOrEmpty(userId) && People.TryGetValue(userId, out var found) ? found : null;
        return new(
            [.. (own?.Folders ?? []).Concat(Everyone?.Folders ?? []).Distinct(StringComparer.Ordinal)],
            own?.NewFiles ?? Everyone?.NewFiles);
    }
}
