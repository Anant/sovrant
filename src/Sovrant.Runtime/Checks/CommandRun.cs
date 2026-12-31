namespace Sovrant.Runtime.Checks;

/// <summary>
/// Set while Sovrant runs a check itself: tells the shell tool where to run it and receives how it ended, so
/// the result is what the command returned and not what anyone says about it.
/// </summary>
public sealed class CommandRun(string folder)
{
    private static readonly AsyncLocal<CommandRun?> s_current = new();

    public static CommandRun? Current
    {
        get => s_current.Value;
        set => s_current.Value = value;
    }

    /// <summary>The directory the command runs in.</summary>
    public string Folder { get; } = folder;

    /// <summary>Null while the command has not run.</summary>
    public int? ExitCode { get; set; }

    /// <summary>How long the command itself took, without any wait for approval.</summary>
    public TimeSpan Duration { get; set; }
}
