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

        var tmpPath = _path + ".tmp";
        await File.WriteAllTextAsync(tmpPath, content, _encoding, ct).ConfigureAwait(false);
        if (!OperatingSystem.IsWindows() && File.Exists(_path))
            File.SetUnixFileMode(tmpPath, File.GetUnixFileMode(_path));
        File.Move(tmpPath, _path, overwrite: true);
    }
}
