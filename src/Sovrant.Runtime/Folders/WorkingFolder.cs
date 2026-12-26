namespace Sovrant.Runtime.Folders;

/// <summary>
/// The code folder a reply works in (Phase 165): commands start there, searches and relative paths are
/// resolved against it. Carried in async-local state, so tools and sub-agents see the same one. Without one,
/// everything uses the directory the app was started in, as before.
/// </summary>
public sealed class WorkingFolder
{
    private static readonly AsyncLocal<WorkingFolder?> s_current = new();

    // Files that are built or run. Documents and notes don't need a build.
    private static readonly HashSet<string> SourceExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".fs", ".fsproj", ".vb", ".razor", ".cshtml", ".axaml", ".xaml", ".props", ".targets", ".sln", ".slnx",
        ".js", ".jsx", ".mjs", ".cjs", ".ts", ".tsx", ".vue", ".svelte", ".css", ".scss",
        ".py", ".go", ".rs", ".java", ".kt", ".kts", ".scala", ".swift", ".m", ".c", ".h", ".cpp", ".hpp", ".cc",
        ".rb", ".php", ".sql", ".sh", ".ps1", ".ipynb",
    };

    private int _changes;

    public WorkingFolder(string path, string sessionId)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(sessionId);
        Path = path;
        SessionId = sessionId;
    }

    /// <summary>The folder.</summary>
    public string Path { get; }

    /// <summary>The conversation, so that each one keeps its own place after <c>cd</c>.</summary>
    public string SessionId { get; }

    public static WorkingFolder? Current => s_current.Value;

    /// <summary>The working folder, or the directory the app runs in when there is none.</summary>
    public static string PathOrCurrent => Current?.Path ?? Directory.GetCurrentDirectory();

    /// <summary>Makes this the working folder until the result is disposed.</summary>
    public IDisposable Begin()
    {
        var previous = s_current.Value;
        s_current.Value = this;
        return new Restorer(previous);
    }

    /// <summary>Records a file the reply wrote. Only source files inside the folder count.</summary>
    public void NoteWrite(string file)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (SourceExtensions.Contains(System.IO.Path.GetExtension(file)) && new FolderScope([Path]).Contains(file))
            Interlocked.Increment(ref _changes);
    }

    /// <summary>Whether a source file changed since this was last asked.</summary>
    public bool TakeChanges() => Interlocked.Exchange(ref _changes, 0) > 0;

    private sealed class Restorer(WorkingFolder? previous) : IDisposable
    {
        public void Dispose() => s_current.Value = previous;
    }
}

/// <summary>
/// Registered by the command line, which keeps working in the directory it was started in rather than in the
/// conversation's folder (Phase 165).
/// </summary>
public sealed class CommandLineWorkingDirectory;

/// <summary>
/// Registered by the command line in <c>--ci</c> and <c>mcp-server</c>, where nobody can be asked: no file is changed outside
/// <paramref name="Folder"/>, and no command that names a path outside it is run.
/// </summary>
public sealed record CommandLineWriteLimit(string Folder);
