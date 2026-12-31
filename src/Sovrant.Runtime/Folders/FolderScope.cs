using Sovrant.Runtime.Governance;

namespace Sovrant.Runtime.Folders;

/// <summary>
/// The folders the running tool may use, so that a search inside an allowed folder does not follow a link out of it.
/// </summary>
public sealed class FolderScope
{
    private static readonly AsyncLocal<FolderScope?> s_current = new();

    private readonly List<FolderLocation> _folders;

    internal FolderScope(IEnumerable<string> folders) => _folders = [.. folders.Select(f => new FolderLocation(f))];

    internal static FolderScope? Current => s_current.Value;

    /// <summary>Limits searches to <paramref name="scope"/> until disposed. Null means no limit.</summary>
    public static IDisposable Begin(FolderScope? scope)
    {
        var previous = s_current.Value;
        s_current.Value = scope;
        return new Restorer(previous);
    }

    /// <summary>Whether the path leads, with links followed, into one of the folders.</summary>
    internal bool Contains(string path) =>
        FolderPath.Normalize(path) is { } text && FolderPath.FollowLinks(text) is { } target && _folders.Exists(f => f.Contains(target));

    private sealed class Restorer(FolderScope? previous) : IDisposable
    {
        public void Dispose() => s_current.Value = previous;
    }
}
