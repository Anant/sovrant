using System.Runtime.InteropServices;

namespace Sovrant.Tools.Core;

/// <summary>Tells the files that can be read as text from those that can't, or shouldn't be opened at all.</summary>
internal static partial class FileKind
{
    private const int SniffBytes = 8 * 1024;

    /// <summary>
    /// Whether reading would wait for another program or never end: a named pipe or a device. Opening a pipe the
    /// ordinary way blocks until something writes to it.
    /// </summary>
    public static bool IsStream(FileInfo file)
    {
        if (OperatingSystem.IsWindows()) return false;
        var path = Path.GetFullPath(file.LinkTarget is null ? file.FullName : file.ResolveLinkTarget(returnFinalTarget: true)!.FullName);
        if (path.StartsWith("/dev/", StringComparison.Ordinal)) return true;

        // Pipes, like some ordinary files, report no length.
        if (new FileInfo(path) is not { Exists: true, Length: 0 }) return false;

        var descriptor = Open(path, OperatingSystem.IsMacOS() ? 0x4 : 0x800); // read only, without waiting
        if (descriptor < 0) return false;
        try { return Seek(descriptor, 0, 1) < 0; } // a pipe has no position
        finally { _ = Close(descriptor); }
    }

    /// <summary>The start of the file when it holds binary data, or null when it looks like text.</summary>
    public static async Task<byte[]?> BinaryStartAsync(string path, CancellationToken ct)
    {
        var buffer = new byte[SniffBytes];
        var stream = File.OpenRead(path);
        await using (stream.ConfigureAwait(false))
        {
            var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
            var start = buffer.AsSpan(0, read);

            // UTF-16 and UTF-32 text is full of zero bytes, and says what it is.
            if (start is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..] or [0, 0, 0xFE, 0xFF, ..]) return null;
            return start.Contains((byte)0) ? buffer[..read] : null;
        }
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = false, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "lseek", SetLastError = false)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern long Seek(int descriptor, long offset, int whence);

    [DllImport("libc", EntryPoint = "close", SetLastError = false)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int Close(int descriptor);
}
