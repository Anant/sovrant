using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Sovrant.Api.Types;
using Sovrant.Tools.Processes;
using Sovrant.Tools.Shell;

namespace Sovrant.Tools.Tasks;

/// <summary>Spawns a shell command as a background task and returns its task ID.</summary>
public sealed class TaskCreateTool : ITool
{
    private const int DefaultTimeoutMs = 300_000; // 5 minutes

    private static readonly ToolDefinition s_definition = new("TaskCreate", CreateSchema())
    {
        Description =
            "Runs a shell command as a background task. Returns a task ID that can be used " +
            "with TaskGet, TaskOutput, and TaskStop. The task runs asynchronously.",
    };

    private readonly BackgroundTaskRegistry _registry;
    private readonly Worktree.WorktreeState _worktree;

    public TaskCreateTool(BackgroundTaskRegistry registry) : this(registry, new Worktree.WorktreeState()) { }

    public TaskCreateTool(BackgroundTaskRegistry registry, Worktree.WorktreeState worktree)
    {
        _registry = registry;
        _worktree = worktree;
    }

    public ToolDefinition Definition => s_definition;

    public Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var command = input.GetStringProp("command");
        if (string.IsNullOrWhiteSpace(command))
            return Task.FromResult("Error: command is required.");

        var description = input.GetStringProp("description", command[..Math.Min(command.Length, 50)]);
        var timeoutMs = input.GetIntProp("timeout", DefaultTimeoutMs);

        var info = new BackgroundTaskInfo
        {
            Command = command,
            Description = description,
        };
        _registry.Add(info);

        // Fire and forget — run the process in background
        _ = RunProcessAsync(info, command, timeoutMs, _worktree.CommandDirectory ?? Directory.GetCurrentDirectory());

        return Task.FromResult(string.Create(CultureInfo.InvariantCulture, $"Task started. ID: {info.Id}\nCommand: {command}"));
    }

    private static async Task RunProcessAsync(BackgroundTaskInfo info, string command, int timeoutMs, string directory)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(info.Cts.Token);
        cts.CancelAfter(timeoutMs);

        // The command goes to a temp file, to avoid shell injection via argument escaping. The shell is the one the
        // Bash tool uses, so the same syntax works in both.
        string shell;
        string[] prefix;
        string script;
        string extension;
        if (OperatingSystem.IsWindows())
        {
            shell = ShellEnvironment.FindPowerShellExecutable() ?? "powershell.exe";
            prefix = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File"];
            script = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" + command;
            extension = ".ps1";
        }
        else
        {
            shell = "/bin/bash";
            prefix = [];
            // Waits for what the command started with "&", so the task runs as long as it does and stopping it stops it.
            script = command + "\n__sovrant_exit=$?\nwait\nexit $__sovrant_exit\n";
            extension = ".sh";
        }

        string? scriptFile = null;
        try
        {
            scriptFile = await ChildProcess.WriteScriptAsync("sovrant_task_", extension, script, cts.Token).ConfigureAwait(false);

            using var process = new Process { StartInfo = ChildProcess.StartInfo(shell, [.. prefix, scriptFile], directory) };
            ChildProcess.Start(process);
            var reading = Task.WhenAll(
                ChildProcess.ReadAsync(process.StandardOutput, text => info.OutputBuffer.Append(text.Span)),
                ChildProcess.ReadAsync(process.StandardError, text => info.OutputBuffer.Append(text.Span)));

            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                await reading.WaitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                ChildProcess.Kill(process);
                throw;
            }

            info.ExitCode = process.ExitCode;
            info.Status = process.ExitCode == 0 ? BackgroundTaskStatus.Completed : BackgroundTaskStatus.Failed;
        }
        catch (OperationCanceledException)
        {
            info.Status = BackgroundTaskStatus.Cancelled;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            info.OutputBuffer.Append($"[error] {ex.Message}\n");
            info.Status = BackgroundTaskStatus.Failed;
        }
        finally
        {
            info.CompletedAt = DateTimeOffset.UtcNow;
            if (scriptFile is not null)
                ChildProcess.DeleteScript(scriptFile);
        }
    }



    private static JsonElement CreateSchema() => JsonElement.Parse("""
        {
            "type": "object",
            "properties": {
                "command":     {"type": "string",  "description": "Shell command to run in the background."},
                "description": {"type": "string",  "description": "Human-readable description."},
                "timeout":     {"type": "integer", "description": "Max runtime in ms (default 300000)."}
            },
            "required": ["command"]
        }
        """);
}
