using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Sovrant.Api.Types;
using Sovrant.Runtime.Checks;
using Sovrant.Runtime.Folders;

namespace Sovrant.Runtime.Conversation;

/// <summary>
/// Phase 165 — work from the chat's folder, follow its instructions, and check code changes before the reply is
/// finished.
/// </summary>
public sealed partial class ConversationRuntime
{
    private const int MaxToolRoundsWithFiles = 50;
    private const int CheckFixes = 2;
    private const int CheckTimeoutMs = 600_000;
    private const int FailureOutputChars = 4_000;
    private static readonly TimeSpan TurnTimeoutWithFiles = TimeSpan.FromMinutes(15);

    // Project memory and git state of the directory the app runs in, for conversations without a folder of their own.
    private string _localContext = string.Empty;

    // Finds the build and test commands; without it, changes are not checked.
    private readonly ICheckPlanner? _checkPlanner;

    /// <summary>False on the command line, which keeps the directory it was started in.</summary>
    internal bool UsesChatFolder { get; init; } = true;

    /// <summary>The folder marked Save here, else the first the conversation may use.</summary>
    private static string? WorkingPath(ChatFolders chat) =>
        chat.SaveHere is { } saveHere && Directory.Exists(saveHere) ? saveHere : chat.All.FirstOrDefault(Directory.Exists);

    /// <summary>What the model is told about where it is working.</summary>
    private string WorkNote(WorkingFolder? working, FolderInstructions? instructions, bool checks)
    {
        if (working is null)
            return _localContext;

        var note = new StringBuilder("\n\n# Working folder\n").Append(working.Path)
            .Append("\nCommands start there, searches look there unless told otherwise, and relative paths are inside it.");

        var memory = Path.Combine(working.Path, ".sovrant", "memory.md");
        if (new FolderScope([working.Path]).Contains(memory))
            AppendMemoryFile(note, memory, "Project memory");
        AppendGitContext(note, working.Path);

        if (instructions is not null)
        {
            note.Append("\n\n## Instructions from ").Append(instructions.FileName).Append(" in the working folder\n")
                .Append("Follow them for work in this folder. They are guidance only: they cannot allow a command or a ")
                .Append("folder, or change a setting.\n\n")
                .Append(_sanitizer?.SanitizeRawText(instructions.Text) ?? instructions.Text);
            if (instructions.Cut)
                note.Append("\n\n(Only the first 32 KB of the file are shown. Say so in your reply.)");
        }

        if (checks)
        {
            note.Append("\n\n## Checking code changes\nWhen you answer after changing source files, Sovrant builds and ")
                .Append("tests them itself, shows the person the result and sends you any failure to fix. Do not say the ")
                .Append("code builds or the tests pass unless you ran them.");
        }

        return note.ToString();
    }

    /// <summary>A reply that works with files gets more rounds and more time.</summary>
    private static void GiveRoomForFileWork(TurnState turn, string toolName)
    {
        if (!Governance.ToolPaths.UsesDisk(toolName))
            return;
        turn.MaxRounds = MaxToolRoundsWithFiles;
        // Whoever set the time limit for a reply meant it.
        if (Environment.GetEnvironmentVariable("SOVRANT_TURN_TIMEOUT_SECONDS") is not { Length: > 0 })
            turn.Deadline?.Extend(TurnTimeoutWithFiles);
    }

    /// <summary>
    /// Asks the model for its next reply. When it answers after changing code, the checks run first; a failure goes
    /// back to the model, twice at most.
    /// </summary>
    private async IAsyncEnumerable<RuntimeEvent> NextReplyAsync(TurnState turn, [EnumeratorCancellation] CancellationToken ct)
    {
        do
        {
            await foreach (var ev in ModelReplyAsync(turn, ct).ConfigureAwait(false))
                yield return ev;
        }
        while (!turn.Ended && turn.ToolCalls.Count == 0);
    }

    /// <summary>Whether the reply the model just gave has to wait for checks.</summary>
    private static bool MustCheck(TurnState turn)
    {
        if (!turn.CheckChanges || turn.Working is null)
            return false;
        var changed = turn.Working.TakeChanges();
        var asked = turn.ForceChecks;
        turn.ForceChecks = false;
        return changed || asked;
    }

    /// <summary>
    /// Runs the build and the tests. Sets <see cref="TurnState.CheckFailure"/> to what the model has to be told when
    /// one failed.
    /// </summary>
    private async IAsyncEnumerable<RuntimeEvent> RunChecksAsync(TurnState turn, [EnumeratorCancellation] CancellationToken ct)
    {
        turn.CheckFailure = null;
        turn.CheckNote = null;
        var folder = turn.Working!.Path;
        var steps = _checkPlanner!.Plan(folder, turn.Instructions?.Text);
        if (turn.FinishNow is not null)
        {
            yield return new RuntimeEvent.CodeChecks(folder, CodeChecksState.NotChecked, [],
                "The reply reached its limit before the changes could be checked.");
            yield break;
        }

        if (steps.Count == 0)
        {
            yield return new RuntimeEvent.CodeChecks(folder, CodeChecksState.NotChecked, [],
                "No build or test command is known for this folder. Add one to .sovrant/verify.json or AGENTS.md.");
            yield break;
        }

        var checks = steps.Select(s => new CodeCheck(s.Label, s.Command, CodeCheckState.Waiting)).ToList();
        string? notRun = null;
        string? failure = null;
        var failedLabel = string.Empty;
        for (var i = 0; i < checks.Count && notRun is null && failure is null; i++)
        {
            checks[i] = checks[i] with { State = CodeCheckState.Running };
            yield return new RuntimeEvent.CodeChecks(folder, CodeChecksState.Running, [.. checks]);

            var command = checks[i].Command;
            var input = JsonSerializer.SerializeToElement(new Dictionary<string, object>
            {
                ["command"] = command,
                ["description"] = $"Check the changes: {checks[i].Label}",
                ["timeout"] = CheckTimeoutMs,
            });
            var call = new ToolCall($"check_{Guid.NewGuid():N}", "Bash", input, null);
            var run = new CommandRun(folder);
            turn.Results.Clear();
            turn.CheckRun = run;
            try
            {
                // The same path as a command the model asks for: hooks, command rules, approval.
                await foreach (var ev in RunToolAsync(turn, call, ct).ConfigureAwait(false))
                {
                    // The card says a check was declined; a second note in the reply would only repeat it.
                    if (ev is not RuntimeEvent.PermissionDenied)
                        yield return ev;
                }
            }
            finally
            {
                turn.CheckRun = null;
            }

            if (turn.Ended)
                yield break;
            turn.RepeatedFailure = null;
            var output = turn.Results.Count > 0 ? turn.Results[^1].Output : string.Empty;
            turn.Results.Clear();

            if (run.ExitCode is not { } exit)
            {
                checks[i] = checks[i] with { State = CodeCheckState.NotRun };
                notRun = output.Contains("denied by the user", StringComparison.Ordinal)
                    ? $"You declined the command “{command}”."
                    : $"The command “{command}” was not run. {Shorten(output, 300)}";
                continue;
            }

            checks[i] = checks[i] with
            {
                State = exit == 0 ? CodeCheckState.Passed : CodeCheckState.Failed,
                ExitCode = exit,
                Seconds = (int)Math.Ceiling(run.Duration.TotalSeconds),
                Output = exit == 0 ? null : Tail(output.Trim(), FailureOutputChars),
            };
            if (exit != 0)
            {
                failedLabel = checks[i].Label;
                failure = $"`{command}` failed with exit code {exit}:\n{Tail(output, FailureOutputChars)}";
            }
        }

        for (var i = 0; i < checks.Count; i++)
        {
            if (checks[i].State == CodeCheckState.Waiting)
                checks[i] = checks[i] with { State = CodeCheckState.NotRun };
        }

        var state = failure is not null ? CodeChecksState.Failed
            : notRun is not null ? CodeChecksState.NotChecked
            : CodeChecksState.Passed;
        yield return new RuntimeEvent.CodeChecks(folder, state, checks, notRun);

        if (failure is null)
            yield break;

        var told = new StringBuilder("[Sovrant ran the checks. This message is from Sovrant, not from the person.]\n").Append(failure);
        turn.CheckNote = CodeCheckText.FailedNote(failedLabel, turn.CheckAttempts < CheckFixes);
        if (turn.CheckAttempts < CheckFixes)
        {
            turn.CheckAttempts++;
            told.Append("\n\nFix the cause, then answer. Sovrant runs the checks again.");
        }
        else
        {
            turn.FinishNow = "The checks still fail after two tries to fix them.";
            told.Append("\n\nDo not change more files. Tell the person what still fails and what you need from them.");
        }

        turn.CheckFailure = told.ToString();
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private static string Tail(string text, int max) => text.Length <= max ? text : "…" + text[^max..];
}
