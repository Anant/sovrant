using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sovrant.Runtime.Governance;

/// <summary>A place on disk that a tool call would use.</summary>
/// <param name="Path">The path as the call gives it.</param>
/// <param name="Writes">Whether the call would create or change something there.</param>
internal readonly record struct ToolPath(string Path, bool Writes);

/// <summary>
/// Finds the paths a tool call names. Exact for the file tools; best effort for shell commands, where
/// variables, scripts and plain relative names are not followed.
/// </summary>
internal static class ToolPaths
{
    private sealed record FileTool(string Property, bool Writes, bool DefaultsToCurrentFolder = false, string? PatternProperty = null);

    private static readonly Dictionary<string, FileTool> FileTools = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Read"] = new("file_path", false),
        ["Write"] = new("file_path", true),
        ["Edit"] = new("file_path", true),
        ["NotebookEdit"] = new("notebook_path", true),
        ["Glob"] = new("path", false, DefaultsToCurrentFolder: true, PatternProperty: "pattern"),
        ["Grep"] = new("path", false, DefaultsToCurrentFolder: true, PatternProperty: "glob"),
        ["LS"] = new("path", false, DefaultsToCurrentFolder: true),
        ["Verify"] = new("path", false, DefaultsToCurrentFolder: true),
        ["EnterWorktree"] = new("path", true),
        ["LspHover"] = new("file_path", false),
        ["LspDefinition"] = new("file_path", false),
        ["LspReferences"] = new("file_path", false),
        ["LspDiagnostics"] = new("file_path", false),
        ["LspRename"] = new("file_path", true),
    };

    // Tool names that execute shell commands
    private static readonly HashSet<string> ShellTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "Bash", "PowerShell", "REPL", "TaskCreate",
    };

    // Arguments that hold what a shell tool runs: "code" for REPL, "command" for the rest
    private static readonly string[] CommandProperties = ["command", "code"];

    // Streams and generators, not places.
    private static readonly HashSet<string> Devices = new(StringComparer.Ordinal)
    {
        "/dev/null", "/dev/zero", "/dev/random", "/dev/urandom", "/dev/tty",
        "/dev/stdin", "/dev/stdout", "/dev/stderr",
    };

    internal static bool IsShellTool(string toolName) => ShellTools.Contains(toolName);

    /// <summary>Whether a tool works on files or runs commands on this machine.</summary>
    internal static bool UsesDisk(string toolName) => IsShellTool(toolName) || FileTools.ContainsKey(toolName);

    /// <summary>The file a call would write, or null when it writes none.</summary>
    internal static string? WrittenFile(string toolName, JsonElement input) =>
        FileTools.TryGetValue(toolName, out var tool) && tool.Writes ? GetText(input, tool.Property) : null;

    /// <summary>
    /// The same call with its path inside <paramref name="folder"/>: a relative path is resolved against it, and
    /// a search that names no path looks there.
    /// </summary>
    internal static JsonElement Anchor(string toolName, JsonElement input, string folder)
    {
        if (!FileTools.TryGetValue(toolName, out var tool) || input.ValueKind != JsonValueKind.Object)
            return input;

        var path = GetText(input, tool.Property);
        if (string.IsNullOrWhiteSpace(path))
        {
            if (!tool.DefaultsToCurrentFolder)
                return input;
            path = folder;
        }
        else if (FolderPath.IsAbsolute(path) || path.StartsWith('~', StringComparison.Ordinal))
        {
            return input;
        }
        else
        {
            path = Path.GetFullPath(path, folder);
        }

        var changed = JsonNode.Parse(input.GetRawText())!.AsObject();
        changed[tool.Property] = path;
        return JsonSerializer.SerializeToElement(changed);
    }

    /// <summary>Every path a call names, whatever kind of tool it is.</summary>
    internal static IEnumerable<ToolPath> Of(string toolName, string? toolInput) =>
        IsShellTool(toolName) && !string.IsNullOrEmpty(toolInput)
            ? OfCommand(GetCommandText(toolInput) ?? toolInput)
            : OfFileTool(toolName, toolInput);

    internal static IEnumerable<ToolPath> OfFileTool(string toolName, string? toolInput)
    {
        if (!FileTools.TryGetValue(toolName, out var tool))
            return [];

        string? path = null;
        string? pattern = null;
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(toolInput) ? "{}" : toolInput);
            path = GetText(document.RootElement, tool.Property);
            pattern = tool.PatternProperty is null ? null : GetText(document.RootElement, tool.PatternProperty);
        }
        catch (JsonException)
        {
            // Not something the tool could read either.
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            if (!tool.DefaultsToCurrentFolder)
                return [];
            path = Directory.GetCurrentDirectory();
        }

        // A search pattern can climb out of the folder it starts in.
        var found = new List<ToolPath> { new(path, tool.Writes) };
        if (pattern is not null && (FolderPath.IsAbsolute(pattern) || HasParentStep(pattern)))
        {
            var wildcard = pattern.IndexOf('*', StringComparison.Ordinal);
            found.Add(new(Path.Combine(path, wildcard < 0 ? pattern : pattern[..wildcard]), tool.Writes));
        }

        return found;
    }

    internal static IEnumerable<ToolPath> OfCommand(string command)
    {
        var found = ReadCommand(command);

        // To a Unix shell "\W" is just "W", so a Windows path is only visible with its backslashes kept.
        return command.Contains('\\', StringComparison.Ordinal)
            ? found.Concat(ReadCommand(command.Replace('\\', '/')).Where(p => FolderPath.HasDrive(p.Path) || HasParentStep(p.Path)))
            : found;
    }

    private static IEnumerable<ToolPath> ReadCommand(string command)
    {
        var files = new List<string>();
        var commands = ShellCommandParser.Parse(command, files);
        return commands
            .Where(words => !ShellCommandParser.HoldsAnotherCommand(words))
            .SelectMany(words => words.Skip(1))
            .Select(word => new ToolPath(PathIn(word), false))
            .Concat(files.Select(file => new ToolPath(file, true)))
            .Where(p => IsPath(p.Path));
    }

    /// <summary>The path in <c>--out=/x</c> or <c>-I/x</c>, or the word itself.</summary>
    private static string PathIn(string word)
    {
        if (word.Contains("://", StringComparison.Ordinal))
            return word;
        var equals = word.IndexOf('=', StringComparison.Ordinal);
        if (equals > 0)
            return word[(equals + 1)..];
        var slash = word.IndexOf('/', StringComparison.Ordinal);
        return word.StartsWith('-', StringComparison.Ordinal) && slash > 0 ? word[slash..] : word;
    }

    private static bool IsPath(string text)
    {
        if (text.Contains("://", StringComparison.Ordinal) || Devices.Contains(text) || text.StartsWith("/dev/fd/", StringComparison.Ordinal))
            return false;

        // To Windows programs, /s is a switch.
        if (OperatingSystem.IsWindows() && text.StartsWith('/', StringComparison.Ordinal) && text.IndexOf('/', 1, StringComparison.Ordinal) < 0)
            return false;

        return FolderPath.IsAbsolute(text) || HasParentStep(text);
    }

    private static bool HasParentStep(string path) => path.Split('/', '\\').Contains("..");

    /// <summary>
    /// Shell tools pass their arguments as JSON, where quotes and other characters are escaped.
    /// Returns what the tool would run, or null when the input is not such an object.
    /// </summary>
    internal static string? GetCommandText(string toolInput)
    {
        if (!toolInput.AsSpan().TrimStart().StartsWith("{"))
            return null;

        try
        {
            using var document = JsonDocument.Parse(toolInput);
            // All of them are checked: a tool ignores arguments it does not know, so a harmless
            // "command" beside REPL's "code" must not hide the code.
            var texts = CommandProperties
                .Select(name => document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString()
                    : null)
                .Where(text => text is not null)
                .ToList();
            return texts.Count == 0 ? null : string.Join('\n', texts);
        }
        catch (JsonException)
        {
            return null; // A plain command can start with a brace too: { cmd; }
        }
    }

    private static string? GetText(JsonElement input, string property) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
