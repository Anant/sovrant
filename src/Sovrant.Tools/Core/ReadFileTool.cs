using System.Globalization;
using System.Text;
using System.Text.Json;
using Sovrant.Api.Types;

namespace Sovrant.Tools.Core;

/// <summary>Reads a file from the local filesystem, returning its content with optional line numbers.</summary>
public sealed class ReadFileTool : ITool
{
    private const int DefaultLines = 2000;
    private const long MaxWholeBytes = 10 * 1024 * 1024;
    private const int MaxOutputChars = 256 * 1024;

    private static readonly ToolDefinition s_definition = new("Read", CreateSchema())
    {
        Description =
            "Reads a file from the local filesystem. Returns file content with line numbers. " +
            "Use offset and limit to read a specific range of lines. " +
            "Supports text files; binary files return a hex summary.",
    };

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var filePath = input.GetStringProp("file_path");
        if (string.IsNullOrWhiteSpace(filePath))
            return "Error: file_path is required.";

        var offset = input.GetIntProp("offset", 0);
        var limit = input.GetIntProp("limit", DefaultLines);
        var ranged = input.TryGetProperty("offset", out _) || input.TryGetProperty("limit", out _);

        if (!File.Exists(filePath))
            return $"Error: file not found: {filePath}";

        try
        {
            var fileInfo = new FileInfo(filePath);
            if (FileKind.IsStream(fileInfo))
                return $"Error: {filePath} is a pipe or a device, not a file.";

            // A link's own length is that of its target's name.
            var length = fileInfo.LinkTarget is null ? fileInfo.Length : new FileInfo(fileInfo.ResolveLinkTarget(true)!.FullName).Length;
            var large = length > MaxWholeBytes;
            if (large && !ranged)
                return $"Error: file is too large to read at once ({length / 1024 / 1024} MB). Use offset and limit to read specific ranges, or use Grep to search within the file.";

            if (await FileKind.BinaryStartAsync(filePath, ct).ConfigureAwait(false) is { } binary)
                return Summarize(filePath, length, binary);

            // offset is the first line number to show (1-based); 0 means from the top.
            var start = Math.Max(0, offset - 1);
            var sb = new StringBuilder();
            var lineNumber = 0;
            var linesRead = 0;
            var stoppedEarly = false;

            using var reader = new StreamReader(filePath);
            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (lineNumber >= start && linesRead < limit)
                {
                    var room = MaxOutputChars - sb.Length;
                    if (room <= 0)
                    {
                        stoppedEarly = true;
                        break;
                    }

                    sb.Append(CultureInfo.InvariantCulture, $"{lineNumber + 1,6}\u2192");
                    if (line.Length > room)
                        sb.Append(line, 0, room).Append(" [line cut]");
                    else
                        sb.Append(line);
                    sb.Append('\n');
                    linesRead++;
                }
                else if (large && lineNumber >= start)
                {
                    // Counting the rest of a huge file isn't worth reading it all.
                    stoppedEarly = true;
                    break;
                }

                lineNumber++;
            }

            var next = start + linesRead + 1;
            if (stoppedEarly)
                sb.Append(CultureInfo.InvariantCulture, $"\n[more lines — use offset={next} to continue]");
            else if (lineNumber > start + linesRead)
                sb.Append(CultureInfo.InvariantCulture, $"\n[{lineNumber - start - linesRead} more lines — use offset={next} to continue]");

            return sb.ToString();
        }
        catch (IOException ex) { return $"Error reading file: {ex.Message}"; }
        catch (UnauthorizedAccessException ex) { return $"Error: access denied: {ex.Message}"; }
    }

    private static string Summarize(string path, long length, byte[] start)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{path} is a binary file of {length} bytes. It starts:\n");
        for (var i = 0; i < Math.Min(start.Length, 256); i += 16)
        {
            var row = start.AsSpan(i, Math.Min(16, Math.Min(start.Length, 256) - i));
            sb.Append(CultureInfo.InvariantCulture, $"{i:x8}  {Convert.ToHexString(row)}\n");
        }

        return sb.ToString().TrimEnd();
    }

    private static JsonElement CreateSchema() => JsonElement.Parse("""
        {
            "type": "object",
            "properties": {
                "file_path": {"type": "string", "description": "Absolute path to the file to read."},
                "offset":    {"type": "integer", "description": "1-based line offset to start reading from."},
                "limit":     {"type": "integer", "description": "Maximum number of lines to return (default 2000)."}
            },
            "required": ["file_path"]
        }
        """);
}
