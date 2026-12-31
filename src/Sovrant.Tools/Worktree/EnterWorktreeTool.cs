using System.Text.Json;
using Sovrant.Api.Types;

namespace Sovrant.Tools.Worktree;

/// <summary>
/// Creates a git worktree at the specified path and branch, then switches the session
/// working context to that worktree so subsequent file/shell operations target it.
/// </summary>
public sealed class EnterWorktreeTool : ITool
{
    private static readonly ToolDefinition s_definition = new("EnterWorktree", CreateSchema())
    {
        Description =
            "Creates a git worktree at a given path and branch. Shell commands then run in that worktree; " +
            "file tools need full paths under it. " +
            "Use ExitWorktree to clean up and return to the main working tree.",
    };

    private readonly WorktreeState _state;
    private readonly ShellSessionState _shell;

    public EnterWorktreeTool(WorktreeState state, ShellSessionState shell)
    {
        _state = state;
        _shell = shell;
    }

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var path = input.GetStringProp("path");
        var branch = input.GetStringProp("branch");

        if (string.IsNullOrWhiteSpace(path))
            return "Error: path is required.";
        if (string.IsNullOrWhiteSpace(branch))
            return "Error: branch is required.";

        if (_state.Current is { } active)
            return $"Error: already in worktree '{active.Path}'. Call ExitWorktree first.";

        // Run: git worktree add <path> <branch>
        // If branch does not exist, add -b to create it.
        var createNew = input.TryGetProperty("create_branch", out var cb) && cb.GetBoolean();
        var gitArgs = createNew
            ? new[] { "worktree", "add", "-b", branch, path }
            : new[] { "worktree", "add", path, branch };

        var from = _shell.CurrentDirectory;
        var (output, exitCode) = await Git.RunAsync(gitArgs, from, ct).ConfigureAwait(false);
        if (exitCode != 0)
            return $"Error: git worktree add\n{output}";

        var worktree = System.IO.Path.GetFullPath(path, from);
        _state.Current = new WorktreeState.Active(worktree, from);
        _shell.CurrentDirectory = worktree;
        return ($"Worktree created at '{worktree}' on branch '{branch}'. Commands now run there. "
            + $"For file tools, use full paths under it.\n{output}").TrimEnd();
    }

    private static JsonElement CreateSchema() => JsonElement.Parse("""
        {
            "type": "object",
            "properties": {
                "path":          {"type": "string",  "description": "Filesystem path for the new worktree directory."},
                "branch":        {"type": "string",  "description": "Branch name to check out in the worktree."},
                "create_branch": {"type": "boolean", "description": "If true, create the branch (-b). Default false."}
            },
            "required": ["path", "branch"]
        }
        """);
}
