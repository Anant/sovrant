using System.Globalization;

namespace Sovrant.Runtime.Checks;

/// <summary>What the Checks card says, the same on Web and Desktop.</summary>
public static class CodeCheckText
{
    public const string Title = "Checks";
    public const string NotCheckedTitle = "These changes were not checked.";
    public const string LimitTitle = "Paused at the limit for one reply.";
    public const string KeptNote = "Your files keep the changes. Nothing is committed.";

    /// <summary>The state in a word or two.</summary>
    public static string Summary(CodeChecksState state, IReadOnlyList<CodeCheck> checks) => state switch
    {
        CodeChecksState.Running => "Running",
        CodeChecksState.Passed => "Passed",
        CodeChecksState.Failed => string.Create(CultureInfo.CurrentCulture, $"{checks.Count(c => c.State == CodeCheckState.Failed)} failed"),
        _ => "Not checked",
    };

    /// <summary>How one command ended, from what it returned.</summary>
    public static string Result(CodeCheck check)
    {
        ArgumentNullException.ThrowIfNull(check);
        return check.State switch
        {
            CodeCheckState.Passed => string.Create(CultureInfo.CurrentCulture, $"{check.Seconds}s"),
            CodeCheckState.Failed => string.Create(CultureInfo.CurrentCulture, $"exit code {check.ExitCode} · {check.Seconds}s"),
            CodeCheckState.NotRun => "not run",
            _ => string.Empty,
        };
    }

    /// <summary>
    /// The card of a reply that ended: checks still running when it was stopped are not checked.
    /// </summary>
    public static Conversation.RuntimeEvent.CodeChecks? Ended(Conversation.RuntimeEvent.CodeChecks? checks) =>
        checks is null || checks.State != CodeChecksState.Running
            ? checks
            : new(checks.Folder, CodeChecksState.NotChecked,
                [.. checks.Checks.Select(c => c.State is CodeCheckState.Running or CodeCheckState.Waiting ? c with { State = CodeCheckState.NotRun } : c)],
                "The reply ended before the checks finished.");

    /// <summary>The line between two answers, so a second one doesn't read as a repeat.</summary>
    public static string FailedNote(string label, bool fixing)
    {
        var (failed, fail) = label switch
        {
            "Build" => ("The build failed", "The build still fails"),
            "Tests" => ("The tests failed", "The tests still fail"),
            _ => ("A check failed", "A check still fails"),
        };
        return fixing ? $"*{failed}, so I'm fixing it.*" : $"*{fail}.*";
    }

    public static string LimitDetail(string limit) => $"{limit}. Nothing is lost.";

    public static string Follows(string fileName, bool cut) => cut ? $"follows {fileName} (first 32 KB)" : $"follows {fileName}";

    public const string GuidanceNote = "Guidance from the folder. It can't allow a command, a folder or anything your settings block.";
}
