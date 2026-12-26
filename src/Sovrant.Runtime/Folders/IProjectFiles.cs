using System.Text.Json.Serialization;

namespace Sovrant.Runtime.Folders;

/// <summary>One file or folder in a project's code folder.</summary>
/// <param name="Name">Its name, without a path.</param>
/// <param name="IsFolder">Whether it is a folder.</param>
/// <param name="Size">A file's size in bytes. Zero for a folder.</param>
/// <param name="Modified">When it last changed.</param>
/// <param name="Items">How many files and folders a folder shows. Null for a file.</param>
public sealed record ProjectFileEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("is_folder")] bool IsFolder,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("modified")] DateTimeOffset Modified,
    [property: JsonPropertyName("items")] int? Items);

/// <summary>What is at one path of a project's code folder.</summary>
/// <param name="Folders">The project's code folders.</param>
/// <param name="Folder">The one listed, or null when the project has none.</param>
/// <param name="Path">The path listed, from that folder, with forward slashes. Empty for the folder itself.</param>
/// <param name="Entries">Folders first, then files.</param>
/// <param name="Truncated">True when there is more than is listed.</param>
public sealed record ProjectFileListing(
    [property: JsonPropertyName("folders")] IReadOnlyList<string> Folders,
    [property: JsonPropertyName("folder")] string? Folder,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("entries")] IReadOnlyList<ProjectFileEntry> Entries,
    [property: JsonPropertyName("truncated")] bool Truncated);

/// <summary>A folder could not be packed, with why in words for the person.</summary>
public sealed class ProjectFileException : Exception
{
    /// <summary>Creates the exception with no message.</summary>
    public ProjectFileException()
    {
    }

    /// <summary>Creates the exception.</summary>
    public ProjectFileException(string message) : base(message)
    {
    }

    /// <summary>Creates the exception with its cause.</summary>
    public ProjectFileException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>
/// The files in a project's code folders, to look at and download (Phase 146 step 2). Nothing here changes a
/// file. Hidden files and folders, system folders and links that leave the code folder are never shown.
/// </summary>
/// <remarks>Callers check that the person may open the project.</remarks>
public interface IProjectFiles
{
    /// <summary>
    /// Lists one path. Without <paramref name="folder"/>, the first code folder. Null when the folder is not
    /// one of the project's, or the path is not a folder that may be shown.
    /// </summary>
    Task<ProjectFileListing?> ListAsync(string projectId, string? folder, string? path, CancellationToken ct = default);

    /// <summary>Opens a file for reading, or null when there is no such file to show.</summary>
    Task<Stream?> OpenAsync(string projectId, string folder, string path, CancellationToken ct = default);

    /// <summary>A .zip of a folder, or null when there is no such folder to show.</summary>
    /// <exception cref="ProjectFileException">The folder holds too much to pack.</exception>
    Task<Stream?> ZipAsync(string projectId, string folder, string? path, CancellationToken ct = default);
}
