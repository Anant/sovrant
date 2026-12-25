namespace Sovrant.Runtime.Checks;

/// <summary>A command that checks code changes, such as the build or the tests (Phase 165).</summary>
public sealed record CheckStep(string Label, string Command);

/// <summary>Finds the commands that check the code in a folder.</summary>
public interface ICheckPlanner
{
    /// <summary>
    /// From <c>.sovrant/verify.json</c>, else the folder's instructions, else the kind of project. Empty when
    /// none is known.
    /// </summary>
    IReadOnlyList<CheckStep> Plan(string folder, string? instructions);
}

/// <summary>How one check stands.</summary>
public enum CodeCheckState
{
    Waiting,
    Running,
    Passed,
    Failed,
    NotRun,
}

/// <summary>One check as it actually ran.</summary>
/// <param name="Label">What it is, such as Build or Tests.</param>
/// <param name="Command">The command.</param>
/// <param name="State">How it stands.</param>
/// <param name="ExitCode">The command's exit code, when it ran.</param>
/// <param name="Seconds">How long it took, when it ran.</param>
/// <param name="Output">The end of what it printed, when it failed.</param>
public sealed record CodeCheck(
    string Label, string Command, CodeCheckState State, int? ExitCode = null, int? Seconds = null, string? Output = null);

/// <summary>How the checks of a reply stand as a whole.</summary>
public enum CodeChecksState
{
    Running,
    Passed,
    Failed,
    NotChecked,
}

/// <summary>The message the Try again and Check now buttons send.</summary>
public static class CodeCheckRequests
{
    public const string CheckAgain = "Build and test the code changes again, and fix what fails.";

    /// <summary>The message the Continue button sends after a reply reached its limit.</summary>
    public const string Continue = "Continue where you left off.";
}
