using System.Text.Json;
using Sovrant.Api.Types;

namespace Sovrant.Tools.Worktree;

/// <summary>
/// Removes the active git worktree and clears the session worktree state,
/// returning subsequent operations to the main working tree.
/// </summary>
public sealed class ExitWorktreeTool : ITool
{
    private static readonly ToolDefinition s_definition = new("ExitWorktree", CreateSchema())
    {
        Description =
            "Removes the active git worktree and returns the session to the main working tree. " +
            "Pass force: true to remove even if there are uncommitted changes.",
    };

    private readonly WorktreeState _state;
    private readonly ShellSessionState _shell;

    public ExitWorktreeTool(WorktreeState state, ShellSessionState shell)
    {
        _state = state;
        _shell = shell;
    }

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        if (_state.Current is not { } active)
            return "No active worktree. Nothing to exit.";
        var path = active.Path;

        var force = input.TryGetProperty("force", out var fv) && fv.GetBoolean();
        var gitArgs = force
            ? new[] { "worktree", "remove", "--force", path }
            : new[] { "worktree", "remove", path };

        // Git can't remove the folder it is run from.
        var (output, exitCode) = await Git.RunAsync(gitArgs, active.PreviousDirectory, ct).ConfigureAwait(false);
        if (exitCode != 0)
            return $"Error removing worktree:\n{output}";

        _state.Current = null;
        _shell.CurrentDirectory = active.PreviousDirectory;
        var result = $"Worktree at '{path}' removed. Session returned to main working tree.";
        return string.IsNullOrEmpty(output) ? result : $"{result}\n{output}";
    }

    private static JsonElement CreateSchema() => JsonElement.Parse("""
        {
            "type": "object",
            "properties": {
                "force": {"type": "boolean", "description": "Force removal even with uncommitted changes. Default false."}
            }
        }
        """);
}
