using System.Text;

namespace Sovrant.Tools.Core;

/// <summary>A text file that is rewritten without losing its encoding, byte-order mark or permissions.</summary>
internal sealed class TextFile
{
    private static readonly UTF8Encoding s_utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _path;
    private readonly Encoding _encoding;

    private TextFile(string path, string content, Encoding encoding)
    {
        _path = path;
        _encoding = encoding;
        Content = content;
    }

    /// <summary>The text, without the byte-order mark.</summary>
    public string Content { get; }

    public static TextFile New(string path) => new(path, string.Empty, s_utf8);

    /// <summary>Reads a file. Returns null when it isn't UTF-8 or UTF-16 text.</summary>
    public static async Task<TextFile?> ReadAsync(string path, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        Encoding encoding = bytes switch
        {
            [0xEF, 0xBB, 0xBF, ..] => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true),
            [0xFF, 0xFE, ..] => new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
            [0xFE, 0xFF, ..] => new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
            _ => s_utf8,
        };

        try
        {
            var skip = encoding.Preamble.Length;
            return new TextFile(path, encoding.GetString(bytes, skip, bytes.Length - skip), encoding);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Writes new text through a temporary file, so a failure leaves the old one in place.</summary>
    public async Task ReplaceAsync(string content, CancellationToken ct)
    {
        // A model that read the file may hand the byte-order mark back as text; don't write it twice.
        if (content is ['\uFEFF', ..] && _encoding.Preamble.Length > 0)
            content = content[1..];

        // Writing to a link changes the file it leads to, and the link stays a link.
        var link = new FileInfo(_path);
        var path = link.LinkTarget is null ? _path : link.ResolveLinkTarget(returnFinalTarget: true)!.FullName;

        // A name of its own, so no file that happens to be there is written over.
        var tmpPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".sovrant-{Guid.NewGuid():N}.tmp");
        UnixFileMode? mode = !OperatingSystem.IsWindows() && File.Exists(path) ? File.GetUnixFileMode(path) : null;
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows() && mode is { } atCreation)
                options.UnixCreateMode = atCreation | UnixFileMode.UserWrite;
            var writer = new StreamWriter(tmpPath, _encoding, options);
            await using (writer.ConfigureAwait(false))
                await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);

            if (!OperatingSystem.IsWindows() && mode is { } kept)
                File.SetUnixFileMode(tmpPath, kept);
            File.Move(tmpPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmpPath))
                File.Delete(tmpPath);
        }
    }
}
