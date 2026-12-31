using System.Text.Json;
using Sovrant.Api.Types;

namespace Sovrant.Tools.Core;

/// <summary>Performs an exact string replacement in a file.</summary>
public sealed class EditFileTool : ITool
{
    private static readonly ToolDefinition s_definition = new("Edit", CreateSchema())
    {
        Description =
            "Performs an exact string replacement in a file. " +
            "The old_string must match exactly, including whitespace, and must appear only once: " +
            "include enough surrounding lines to identify the place, or set replace_all to true " +
            "to change every occurrence.",
    };

    public ToolDefinition Definition => s_definition;

    public async Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        var filePath = input.GetStringProp("file_path");
        if (string.IsNullOrWhiteSpace(filePath))
            return "Error: file_path is required.";

        if (!input.TryGetProperty("old_string", out var oldProp))
            return "Error: old_string is required.";
        if (!input.TryGetProperty("new_string", out var newProp))
            return "Error: new_string is required.";

        var oldString = oldProp.GetString() ?? string.Empty;
        var newString = newProp.GetString() ?? string.Empty;
        var replaceAll = input.GetBoolProp("replace_all", false);

        if (string.IsNullOrEmpty(oldString))
            return "Error: old_string must not be empty.";

        if (!File.Exists(filePath))
            return $"Error: file not found: {filePath}";

        try
        {
            if (FileKind.IsStream(new FileInfo(filePath)))
                return $"Error: {filePath} is a pipe or a device, not a file.";

            var file = await TextFile.ReadAsync(filePath, ct).ConfigureAwait(false);
            if (file is null)
                return $"Error: {filePath} is not UTF-8 or UTF-16 text, so editing it would damage it.";

            var content = file.Content;

            // Files with Windows line endings: the text to find is usually written with "\n" only.
            if (!content.Contains(oldString, StringComparison.Ordinal) && content.Contains("\r\n", StringComparison.Ordinal))
                oldString = ToCrLf(oldString);
            if (content.Contains("\r\n", StringComparison.Ordinal))
                newString = ToCrLf(newString);

            var count = CountOccurrences(content, oldString);
            if (count == 0)
                return $"Error: old_string not found in {filePath}";
            if (count > 1 && !replaceAll)
                return $"Error: old_string appears {count} times in {filePath}. Nothing was changed. " +
                       "Include more surrounding lines so it matches one place, or set replace_all to true.";

            var updated = content.Replace(oldString, newString, StringComparison.Ordinal);
            await file.ReplaceAsync(updated, ct).ConfigureAwait(false);
            return $"Edited {filePath} — replaced {count} occurrence(s).";
        }
        catch (IOException ex) { return $"Error editing file: {ex.Message}"; }
        catch (UnauthorizedAccessException ex)
        {
            return OperatingSystem.IsWindows()
                ? $"Error: access denied editing {filePath}. Try restarting as Administrator. ({ex.Message})"
                : $"Error: access denied: {ex.Message}";
        }
    }

    private static string ToCrLf(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal);

    private static int CountOccurrences(string text, string pattern)
    {
        var count = 0;
        var idx = 0;
        while ((idx = text.IndexOf(pattern, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += pattern.Length;
        }

        return count;
    }

    private static JsonElement CreateSchema() => JsonElement.Parse("""
        {
            "type": "object",
            "properties": {
                "file_path":   {"type": "string",  "description": "Absolute path to the file."},
                "old_string":  {"type": "string",  "description": "Exact text to replace."},
                "new_string":  {"type": "string",  "description": "Replacement text."},
                "replace_all": {"type": "boolean", "description": "Replace all occurrences (default false)."}
            },
            "required": ["file_path", "old_string", "new_string"]
        }
        """);
}
