using Microsoft.Extensions.FileSystemGlobbing.Abstractions;
using Sovrant.Runtime.Config;

namespace Sovrant.Tools.Core;

/// <summary>
/// A folder as file searches walk it. A folder that can't be read is passed over instead of failing the search,
/// and a link that leads back to a folder already being walked isn't followed.
/// </summary>
internal sealed class SearchDirectory : DirectoryInfoBase
{
    private readonly DirectoryInfo _directory;
    private readonly SearchDirectory? _parent;

    // Where the folder really is, with links followed.
    private readonly string _real;

    public SearchDirectory(string root) : this(new DirectoryInfo(root), null, RealPath(new DirectoryInfo(root))) { }

    private SearchDirectory(DirectoryInfo directory, SearchDirectory? parent, string real)
    {
        _directory = directory;
        _parent = parent;
        _real = real;
    }

    public override string Name => _directory.Name;
    public override string FullName => _directory.FullName;
    public override DirectoryInfoBase? ParentDirectory => _parent;

    public override IEnumerable<FileSystemInfoBase> EnumerateFileSystemInfos()
    {
        FileSystemInfo[] entries;
        try
        {
            entries = _directory.GetFileSystemInfos();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            yield break;
        }

        foreach (var entry in entries)
        {
            if (entry is not DirectoryInfo directory)
                yield return new FileInfoWrapper((FileInfo)entry);
            else if (Child(directory) is { } child)
                yield return child;
        }
    }

    public override DirectoryInfoBase GetDirectory(string path) =>
        path == ".."
            ? new SearchDirectory(new DirectoryInfo(Path.Combine(_directory.FullName, path)), this, _real)
            : Child(new DirectoryInfo(Path.Combine(_directory.FullName, path)))
              ?? new SearchDirectory(new DirectoryInfo(Path.Combine(_directory.FullName, path, "\u0001")), this, _real);

    public override FileInfoBase GetFile(string path) => new FileInfoWrapper(new FileInfo(Path.Combine(_directory.FullName, path)));

    private SearchDirectory? Child(DirectoryInfo directory)
    {
        if (directory.LinkTarget is null)
            return new SearchDirectory(directory, this, Path.Combine(_real, directory.Name));

        var real = RealPath(directory);
        for (var walked = this; walked is not null; walked = walked._parent)
        {
            if (PathGuard.IsUnder(real, walked._real)) return null;
        }

        return new SearchDirectory(directory, this, real);
    }

    private static string RealPath(DirectoryInfo directory)
    {
        try
        {
            return Path.GetFullPath(directory.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? directory.FullName);
        }
        catch (IOException)
        {
            return directory.FullName;
        }
    }
}
