using Sovrant.Runtime.Governance;

namespace Sovrant.Runtime.Session;

/// <summary>
/// Phase 152 — what a reply did that another version of it does not undo, to say so before one is made.
/// </summary>
public static class ReplyChanges
{
    private static readonly HashSet<string> FileTools = new(["Write", "WriteFile", "Edit", "EditFile", "NotebookEdit"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> CommandTools = new(["Bash", "PowerShell", "REPL", "TaskCreate"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A sentence such as "This reply changed files." about the reply to the message <paramref name="userEntryId"/>, or null
    /// when it changed nothing. With <paramref name="andLater"/>, everything after the message counts.
    /// </summary>
    public static string? Describe(IReadOnlyList<SessionEntry> entries, string userEntryId, bool andLater = false)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var done = entries
            .SkipWhile(e => e.Id != userEntryId)
            .Skip(1)
            .TakeWhile(e => andLater || e.Role != "user")
            .Where(e => e.Role == "tool_result" && !e.IsError && e.ToolName is { } tool && GraduatedToolTiers.GetTier(tool) != ToolTier.Safe)
            .Select(e => e.ToolName!)
            .ToList();
        if (done.Count == 0) return null;

        var files = done.Any(FileTools.Contains);
        var commands = done.Any(CommandTools.Contains);
        var what = (files, commands) switch
        {
            (true, true) => "changed files and ran commands",
            (true, false) => "changed files",
            (false, true) => "ran commands",
            _ => "made changes",
        };
        return andLater ? $"Sovrant {what} after this message." : $"This reply {what}.";
    }
}
