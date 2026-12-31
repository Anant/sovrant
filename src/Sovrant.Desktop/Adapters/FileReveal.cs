using System.Diagnostics;

namespace Sovrant.Desktop.Adapters;

/// <summary>
/// Shows a file in the system file manager, whichever operating system the app runs on: Explorer on Windows (with the file selected),
/// Finder on macOS (revealed), and on Linux the folder in the default file manager, since there is no portable "select this file".
/// Arguments are passed as a list, so a path with quotes or spaces needs no escaping. Best effort: it returns false instead of throwing.
/// </summary>
public static class FileReveal
{
    /// <summary>Opens the file manager at <paramref name="path"/> (a file or a folder). Returns whether a file manager was started.</summary>
    public static bool Reveal(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var psi = Build(path, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), File.Exists(path));
            return Process.Start(psi) is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }

    /// <summary>The process to start for each system; separate so it can be tested without launching anything.</summary>
    public static ProcessStartInfo Build(string path, bool windows, bool mac, bool isFile)
    {
        if (windows)
        {
            var psi = new ProcessStartInfo("explorer.exe");
            if (isFile) psi.ArgumentList.Add("/select," + path); else psi.ArgumentList.Add(path);
            return psi;
        }

        if (mac)
        {
            var psi = new ProcessStartInfo("open");
            if (isFile) psi.ArgumentList.Add("-R");
            psi.ArgumentList.Add(path);
            return psi;
        }

        // Linux and other Unix systems: hand the folder to the desktop's default handler (xdg-open under the hood).
        var folder = isFile ? Path.GetDirectoryName(path) ?? "." : path;
        return new ProcessStartInfo(folder) { UseShellExecute = true };
    }
}
