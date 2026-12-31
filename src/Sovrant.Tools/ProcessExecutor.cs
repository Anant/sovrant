using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sovrant.Tools.Processes;

namespace Sovrant.Tools;

/// <summary>
/// Shared helper for spawning a process, capturing stdout/stderr, and handling
/// timeout. Reduces duplication across BashTool, PowerShellTool, ReplTool, etc.
/// </summary>
internal static class ProcessExecutor
{
    // How long output is still waited for once a command has ended. Only a program left running holds it open.
    private static readonly TimeSpan s_drain = TimeSpan.FromMilliseconds(500);

    /// <summary>Result of a process execution.</summary>
    internal readonly record struct Result(string Output, int ExitCode);

    /// <summary>
    /// Runs a process to completion, capturing stdout and stderr. A timeout or a cancel stops the process and
    /// everything it started.
    /// </summary>
    /// <param name="fileName">The executable to run.</param>
    /// <param name="arguments">Arguments to pass (added via <see cref="ProcessStartInfo.ArgumentList"/>).</param>
    /// <param name="timeoutMs">Maximum runtime in milliseconds.</param>
    /// <param name="outputCapChars">Maximum characters to keep per stream, from its start and end.</param>
    /// <param name="workingDirectory">
    /// Optional cwd for the spawned process. When null, the child inherits the
    /// current process's cwd (default .NET behavior). Phase 43 — shell tools
    /// pass in a logical cwd tracked across invocations so <c>cd</c> persists.
    /// </param>
    /// <param name="ct">Caller cancellation token.</param>
    internal static async Task<Result> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        int timeoutMs,
        int outputCapChars = BoundedOutput.DefaultCapChars,
        string? workingDirectory = null,
        CancellationToken ct = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        using var process = new Process { StartInfo = ChildProcess.StartInfo(fileName, arguments, workingDirectory) };
        try
        {
            ChildProcess.Start(process);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return new Result($"Error: failed to start '{fileName}': {ex.Message}", -1);
        }

        var stdout = new BoundedOutput(outputCapChars);
        var stderr = new BoundedOutput(outputCapChars);
        var reading = Task.WhenAll(
            ChildProcess.ReadAsync(process.StandardOutput, text => stdout.Append(text.Span)),
            ChildProcess.ReadAsync(process.StandardError, text => stderr.Append(text.Span)));

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ChildProcess.Kill(process);
            ct.ThrowIfCancellationRequested();
            timedOut = true;
        }

        await Task.WhenAny(reading, Task.Delay(s_drain, CancellationToken.None)).ConfigureAwait(false);

        var exitCode = timedOut ? -1 : process.ExitCode;
        var result = new StringBuilder(stdout.ToString());
        var errors = stderr.ToString();
        if (errors.Length > 0) result.Append(CultureInfo.InvariantCulture, $"[stderr]\n{errors}");

        if (timedOut)
        {
            result.Insert(0, string.Create(CultureInfo.InvariantCulture,
                $"Error: command timed out after {timeoutMs} ms and was stopped.\n"));
        }
        else if (exitCode != 0 || result.Length == 0)
        {
            result.Append(CultureInfo.InvariantCulture, $"{(result.Length > 0 ? "\n" : string.Empty)}[exit code: {exitCode}]");
        }

        return new Result(result.ToString(), exitCode);
    }

    /// <summary>
    /// Writes <paramref name="content"/> to a temp file, runs <paramref name="fileName"/>
    /// with the file as an argument, then deletes the temp file.
    /// </summary>
    internal static async Task<Result> RunWithTempFileAsync(
        string fileName,
        IReadOnlyList<string> prefixArgs,
        string content,
        string tempFileExtension,
        int timeoutMs,
        int outputCapChars = BoundedOutput.DefaultCapChars,
        string? workingDirectory = null,
        CancellationToken ct = default)
    {
        var scriptFile = await ChildProcess.WriteScriptAsync("sovrant_", tempFileExtension, content, ct).ConfigureAwait(false);
        try
        {
            var args = new List<string>(prefixArgs) { scriptFile };
            return await RunAsync(fileName, args, timeoutMs, outputCapChars, workingDirectory, ct).ConfigureAwait(false);
        }
        finally
        {
            ChildProcess.DeleteScript(scriptFile);
        }
    }
}
