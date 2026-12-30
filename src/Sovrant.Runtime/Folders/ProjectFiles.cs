using System.IO.Compression;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Folders;

/// <summary><see cref="IProjectFiles"/> over this machine's disk.</summary>
internal sealed class ProjectFiles(IFolderService folders, ILiveSettings<GovernanceConfig> governance) : IProjectFiles
{
    private const int MaxEntries = 2_000;
    private const int MaxZipFiles = 20_000;
    private const long MaxZipBytes = 500L * 1024 * 1024;

    /// <summary>A place inside a code folder that may be shown.</summary>
    private sealed record Place(string Root, string Real, string Path);

    public async Task<ProjectFileListing?> ListAsync(string projectId, string? folder, string? path, CancellationToken ct = default)
    {
        var listed = (await folders.GetAsync(FolderOwner.Project, projectId, ct).ConfigureAwait(false)).Listed;
        if (string.IsNullOrEmpty(folder))
        {
            if (listed.Count == 0)
                return new ProjectFileListing([], null, string.Empty, [], false);
            folder = listed[0];
        }

        var limit = FolderLimit.From(governance.Current);
        if (!listed.Contains(folder) || Resolve(limit, folder, path) is not { } place || !Directory.Exists(place.Real))
            return null;

        return await Task.Run(() =>
        {
            var entries = new List<ProjectFileEntry>();
            foreach (var (info, real) in Visible(limit, place.Root, place.Real))
            {
                ct.ThrowIfCancellationRequested();
                entries.Add(info is DirectoryInfo
                    ? new ProjectFileEntry(info.Name, true, 0, info.LastWriteTimeUtc, Visible(limit, place.Root, real).Take(MaxEntries).Count())
                    : new ProjectFileEntry(info.Name, false, new FileInfo(real).Length, File.GetLastWriteTimeUtc(real), null));
                if (entries.Count > MaxEntries)
                    break;
            }

            var truncated = entries.Count > MaxEntries;
            return new ProjectFileListing(
                listed, folder, place.Path,
                [.. entries.Take(MaxEntries).OrderByDescending(e => e.IsFolder).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)],
                truncated);
        }, ct).ConfigureAwait(false);
    }

    public async Task<Stream?> OpenAsync(string projectId, string folder, string path, CancellationToken ct = default)
    {
        if (await FindAsync(projectId, folder, path, ct).ConfigureAwait(false) is not { } place || !File.Exists(place.Real))
            return null;
        try
        {
            // The resolved path is opened, not the link that led to it.
            return new FileStream(place.Real, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task<Stream?> ZipAsync(string projectId, string folder, string? path, CancellationToken ct = default)
    {
        if (await FindAsync(projectId, folder, path, ct).ConfigureAwait(false) is not { } place || !Directory.Exists(place.Real))
            return null;

        var limit = FolderLimit.From(governance.Current);
        var temp = new FileStream(
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"sovrant-{Guid.NewGuid():N}.zip"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        var done = false;
        try
        {
            await Task.Run(() => Pack(temp, limit, place, ct), ct).ConfigureAwait(false);
            temp.Position = 0;
            done = true;
            return temp;
        }
        finally
        {
            if (!done)
                await temp.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static void Pack(Stream target, FolderLimit limit, Place place, CancellationToken ct)
    {
        using var zip = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true);
        var pending = new Stack<(string Real, string Name)>();
        pending.Push((place.Real, string.Empty));
        var files = 0;
        long bytes = 0;
        while (pending.TryPop(out var folder))
        {
            foreach (var (info, real) in Visible(limit, place.Root, folder.Real))
            {
                ct.ThrowIfCancellationRequested();
                if (info is DirectoryInfo)
                {
                    // A linked folder is not walked into: links can go round in circles.
                    if (info.LinkTarget is null)
                        pending.Push((real, $"{folder.Name}{info.Name}/"));
                    continue;
                }

                var added = Add(zip, real, folder.Name + info.Name, MaxZipBytes - bytes);
                if (added is null)
                    continue;
                bytes += added.Value;
                if (++files > MaxZipFiles || bytes > MaxZipBytes)
                    throw new ProjectFileException("This folder is too large to download as one file. Download a folder inside it.");
            }
        }
    }

    /// <summary>
    /// Puts one file in the zip and returns its size, or null when it cannot be read. A file larger than
    /// <paramref name="room"/> is not copied, only counted.
    /// </summary>
    private static long? Add(ZipArchive zip, string path, string name, long room)
    {
        FileStream source;
        try
        {
#pragma warning disable CA2000 // disposed by the using below
            source = File.OpenRead(path);
#pragma warning restore CA2000
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        using (source)
        {
            var size = source.Length;
            if (size <= room)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                source.CopyTo(entry);
            }

            return size;
        }
    }

    private async Task<Place?> FindAsync(string projectId, string folder, string? path, CancellationToken ct)
    {
        var listed = (await folders.GetAsync(FolderOwner.Project, projectId, ct).ConfigureAwait(false)).Listed;
        return listed.Contains(folder) ? Resolve(FolderLimit.From(governance.Current), folder, path) : null;
    }

    private static bool IsHidden(string name) => name.StartsWith('.', StringComparison.Ordinal);

    private static Place? Resolve(FolderLimit limit, string folder, string? path)
    {
        var parts = (path ?? string.Empty).Split(OperatingSystem.IsWindows() ? ['/', '\\'] : ['/'], StringSplitOptions.RemoveEmptyEntries);
        // A leading dot covers "." and ".." as well as hidden names.
        if (parts.Any(p => IsHidden(p) || p.Contains('\0', StringComparison.Ordinal) || (OperatingSystem.IsWindows() && p.Contains(':', StringComparison.Ordinal))))
            return null;
        if (FolderPath.Normalize(folder) is not { } normalized || FolderPath.FollowLinks(normalized) is not { } root)
            return null;

        var relative = string.Join('/', parts);
        var real = relative.Length == 0 ? root : Real(limit, root, $"{root}/{relative}");
        if (real is null || limit.Check(real.Length == 0 ? "/" : real, writes: true).Outcome != FolderOutcome.Allowed)
            return null;

        return new Place(root, real, relative);
    }

    /// <summary>Where a path really leads, or null when that is outside the code folder, hidden or not allowed.</summary>
    private static string? Real(FolderLimit limit, string root, string path)
    {
        if (FolderPath.FollowLinks(path) is not { } real)
            return null;
        var comparison = FolderPath.IgnoresCase(root) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!real.Equals(root, comparison) && !real.StartsWith(root + "/", comparison))
            return null;
        if (real[root.Length..].Split('/').Any(IsHidden))
            return null;
        return limit.Check(real, writes: true).Outcome == FolderOutcome.Allowed ? real : null;
    }

    private static IEnumerable<(FileSystemInfo Info, string Real)> Visible(FolderLimit limit, string root, string folder)
    {
        var options = new EnumerationOptions
        {
            // Hidden covers dot files here and hidden files on Windows.
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            IgnoreInaccessible = true,
        };
        foreach (var info in new DirectoryInfo(folder.Length == 0 ? "/" : folder).EnumerateFileSystemInfos("*", options))
        {
            if (IsHidden(info.Name) || Real(limit, root, $"{folder}/{info.Name}") is not { } real)
                continue;
            // A link to nothing has nothing to show.
            if (info is DirectoryInfo ? Directory.Exists(real) : File.Exists(real))
                yield return (info, real);
        }
    }
}
