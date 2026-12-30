using System.Diagnostics;
using Sovrant.Tools.Processes;

namespace Sovrant.Tools.Worktree;

internal static class Git
{
    internal static async Task<(string Output, int ExitCode)> RunAsync(
        IReadOnlyList<string> arguments, string workingDirectory, CancellationToken ct)
    {
        var result = await ProcessExecutor.RunAsync(
            "git", arguments, timeoutMs: 120_000, workingDirectory: workingDirectory, ct: ct).ConfigureAwait(false);
        return (result.Output.Trim(), result.ExitCode);
    }
}
