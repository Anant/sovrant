using System.Text.Json.Serialization;

namespace Sovrant.Runtime.Folders;

/// <summary>A code folder on the server.</summary>
/// <param name="Path">The folder, as the admin wrote it.</param>
/// <param name="Git">Whether it is a Git checkout. Null when the server cannot find it.</param>
public sealed record CodeFolderLocation(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("git")] bool? Git);

/// <summary>A project that code folders can be given to.</summary>
public sealed record CodeFolderProject(
    [property: JsonPropertyName("project_id")] string ProjectId,
    [property: JsonPropertyName("name")] string Name);

/// <summary>What Governance → Code folders shows.</summary>
/// <param name="Folders">The code folders.</param>
/// <param name="Use">Which projects and people work in them.</param>
/// <param name="Projects">Every project on the server.</param>
public sealed record CodeFolderSettings(
    [property: JsonPropertyName("folders")] IReadOnlyList<CodeFolderLocation> Folders,
    [property: JsonPropertyName("use")] CodeFolderUse Use,
    [property: JsonPropertyName("projects")] IReadOnlyList<CodeFolderProject> Projects);

/// <summary>
/// The code folders of a shared server and who works in them (Phase 167), for an admin who is not on the
/// server's machine (Phase 146 step 2).
/// </summary>
/// <remarks>Callers check that the person is an admin.</remarks>
public interface ICodeFolderAdmin
{
    /// <summary>The code folders as they are.</summary>
    Task<CodeFolderSettings> GetAsync(CancellationToken ct = default);

    /// <summary>Saves the code folders and who works in them. Returns why not, or null when saved.</summary>
    Task<string?> SaveAsync(IReadOnlyList<string> folders, CodeFolderUse use, CancellationToken ct = default);
}
