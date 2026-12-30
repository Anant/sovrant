using System.Text.Json;
using Sovrant.Api.Types;

namespace Sovrant.Tools.Extended;

/// <summary>Executes a PowerShell command using pwsh or powershell.exe.</summary>
public sealed class PowerShellTool : ITool
{
    private const int DefaultTimeoutMs = 120_000;

    private static readonly ToolDefinition s_definition = new("PowerShell", CreateSchema())
    {
        Description =
            "Executes a PowerShell command using pwsh (PowerShell 7+) or powershell.exe. " +
            "Returns combined stdout and stderr. Primarily useful on Windows.",
    };

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var command = input.GetStringProp("command");
        if (string.IsNullOrWhiteSpace(command))
            return "Error: command is required.";

        var timeoutMs = input.GetIntProp("timeout", DefaultTimeoutMs);
        var shell = FindPowerShell();

        // Run from a file: Windows limits how long a command line can be, and nothing needs escaping.
        var script = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" + command
            + "\nif (-not $?) { if ($LASTEXITCODE) { exit $LASTEXITCODE } else { exit 1 } }\n";

        try
        {
            var result = await ProcessExecutor.RunWithTempFileAsync(
                shell, ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File"], script, ".ps1",
                timeoutMs, workingDirectory: Sovrant.Runtime.Folders.WorkingFolder.Current?.Path, ct: ct).ConfigureAwait(false);
            return result.Output;
        }
        catch (InvalidOperationException ex) { return $"Error starting PowerShell: {ex.Message}"; }
        catch (IOException ex) { return $"Error running PowerShell: {ex.Message}"; }
    }

    private static string FindPowerShell()
    {
        // Prefer pwsh (cross-platform PS7+), fall back to powershell.exe on Windows
        if (OperatingSystem.IsWindows())
        {
            var pwsh = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "PowerShell", "7", "pwsh.exe");
            return File.Exists(pwsh) ? pwsh : "powershell.exe";
        }

        return "pwsh";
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
