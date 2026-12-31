using System.Text.Json;
using Sovrant.Api.Types;
using Sovrant.Tools.Shell;

namespace Sovrant.Tools.Extended;

/// <summary>Executes a PowerShell command using pwsh or powershell.exe.</summary>
public sealed class PowerShellTool : ITool
{
    private const int DefaultTimeoutMs = 120_000;
    private static readonly string[] s_usualFolders = ["/usr/local/bin", "/opt/homebrew/bin", "/usr/bin", "/snap/bin"];

    private static readonly ToolDefinition s_definition = new("PowerShell", CreateSchema())
    {
        Description =
            "Executes a PowerShell command using pwsh (PowerShell 7+) or powershell.exe. " +
            "Returns combined stdout and stderr. Primarily useful on Windows.",
    };

    private readonly Worktree.WorktreeState _worktree;

    public PowerShellTool() : this(new Worktree.WorktreeState()) { }

    public PowerShellTool(Worktree.WorktreeState worktree) => _worktree = worktree;

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var command = input.GetStringProp("command");
        if (string.IsNullOrWhiteSpace(command))
            return "Error: command is required.";

        var timeoutMs = input.GetIntProp("timeout", DefaultTimeoutMs);
        var shell = Find() ?? (OperatingSystem.IsWindows() ? "powershell.exe" : "pwsh");

        // Run from a file: Windows limits how long a command line can be, and nothing needs escaping.
        var script = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" + command
            + "\nif (-not $?) { if ($LASTEXITCODE) { exit $LASTEXITCODE } else { exit 1 } }\n";

        try
        {
            var result = await ProcessExecutor.RunWithTempFileAsync(
                shell, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File"], script, ".ps1",
                timeoutMs, workingDirectory: _worktree.CommandDirectory, ct: ct).ConfigureAwait(false);
            return result.Output;
        }
        catch (InvalidOperationException ex) { return $"Error starting PowerShell: {ex.Message}"; }
        catch (IOException ex) { return $"Error running PowerShell: {ex.Message}"; }
    }

    /// <summary>The PowerShell to run, or <see langword="null"/> when none is installed.</summary>
    internal static string? Find()
    {
        if (OperatingSystem.IsWindows())
            return ShellEnvironment.FindPowerShellExecutable();

        // An app opened from the macOS Finder has a short PATH, so the usual places are looked in too.
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(s_usualFolders)
            .Select(folder => Path.Combine(folder, "pwsh"))
            .FirstOrDefault(File.Exists);
    }

    private static JsonElement CreateSchema() => JsonElement.Parse("""
        {
            "type": "object",
            "properties": {
                "command":     {"type": "string",  "description": "PowerShell command or script to execute."},
                "description": {"type": "string",  "description": "Brief description for display."},
                "timeout":     {"type": "integer", "description": "Timeout in milliseconds (default 120000)."}
            },
            "required": ["command"]
        }
        """);
}
