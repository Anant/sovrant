using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Sovrant.Tools.Processes;

/// <summary>What every process a tool starts has in common: what it is given, and how it is stopped.</summary>
internal static class ChildProcess
{
    // The keys Sovrant itself reads from the environment (see EnvCredentialSeeder). A command has no use for them.
    private static readonly HashSet<string> s_ownSecrets = new(StringComparer.OrdinalIgnoreCase)
    {
        "LLM_API_KEY", "OPENAI_API_KEY", "PROVIDER_API_KEY", "OPENROUTER_API_KEY", "BRAVE_API_KEY", "FIRECRAWL_API_KEY",
    };

    private static readonly string[] s_secretWords = ["KEY", "TOKEN", "SECRET", "PASSWORD", "CONNECTION"];

    // Variables that name a file or a folder rather than holding the secret.
    private static readonly string[] s_locations = ["_PATH", "_ROOT"];

    internal static bool IsSovrantSecret(string name) =>
        s_ownSecrets.Contains(name)
        || (name.StartsWith("SOVRANT_", StringComparison.OrdinalIgnoreCase)
            && s_secretWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))
            && !s_locations.Any(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// A start description with output captured, nothing to type into (a command that waits for an answer gets
    /// end of input at once) and without Sovrant's own keys.
    /// </summary>
    internal static ProcessStartInfo StartInfo(string fileName, IEnumerable<string> arguments, string? workingDirectory)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (OperatingSystem.IsWindows())
        {
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
        }
        if (!string.IsNullOrEmpty(workingDirectory))
            psi.WorkingDirectory = workingDirectory;
        foreach (var argument in arguments)
            psi.ArgumentList.Add(argument);
        foreach (var name in psi.Environment.Keys.Where(IsSovrantSecret).ToList())
            psi.Environment.Remove(name);
        return psi;
    }

    /// <summary>Starts the process and closes its input.</summary>
    internal static void Start(Process process)
    {
        process.Start();
        process.StandardInput.Close();
    }

    /// <summary>Stops the process and everything it started.</summary>
    internal static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            // Already gone, or a child that can't be signalled.
            Trace.TraceWarning("Could not stop every process of a command: {0}", ex.Message);
        }
    }

    /// <summary>
    /// Reads a stream until it closes. A program left running in the background keeps it open, so it is read on
    /// (and that program doesn't break when it writes) after the command itself has finished.
    /// </summary>
    internal static async Task ReadAsync(StreamReader reader, Action<ReadOnlyMemory<char>> onText)
    {
        var buffer = new char[4096];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
                onText(buffer.AsMemory(0, read));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            Trace.TraceInformation("A command's output closed early: {0}", ex.Message);
        }
    }

    /// <summary>A new script in the temporary folder that only this user can read.</summary>
    internal static async Task<string> WriteScriptAsync(string prefix, string extension, string content, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{prefix}{Guid.NewGuid():N}{extension}");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        // Windows PowerShell 5.1 reads a script without a byte-order mark as the local code page.
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: extension == ".ps1");
        var writer = new StreamWriter(path, encoding, options);
        await using (writer.ConfigureAwait(false))
            await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);
        return path;
    }

    internal static void DeleteScript(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Failed to clean up temp script {0}: {1}", path, ex.Message);
        }
    }
}
