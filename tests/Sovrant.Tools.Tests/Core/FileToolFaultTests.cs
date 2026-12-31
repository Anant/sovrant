using System.Text.Json;
using Sovrant.Tools.Core;

namespace Sovrant.Tools.Tests.Core;

/// <summary>Reading, searching and editing files without losing or missing anything.</summary>
public sealed class FileToolFaultTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"sovrant-files-{Guid.NewGuid():N}");

    public FileToolFaultTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string Put(string relativePath, string content)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static Task<string> Run(ITool tool, object input) =>
        tool.ExecuteAsync(JsonSerializer.SerializeToElement(input));

    [Fact]
    public async Task Read_starts_at_the_line_asked_for()
    {
        var path = Put("a.txt", "one\ntwo\nthree\nfour\n");

        var result = await Run(new ReadFileTool(), new { file_path = path, offset = 2, limit = 1 });

        Assert.Contains("2→two", result, StringComparison.Ordinal);
        Assert.DoesNotContain("three", result, StringComparison.Ordinal);
        Assert.Contains("offset=3", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Grep_type_filter_searches_folders_below()
    {
        Put("src/deep/Foo.cs", "class Foo { }");
        Put("src/deep/Foo.txt", "class Foo");

        var result = await Run(new GrepTool(), new { pattern = "Foo", path = _root, glob = "*.cs" });

        Assert.Contains("Foo.cs", result, StringComparison.Ordinal);
        Assert.DoesNotContain("Foo.txt", result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Searches_skip_packages_and_build_output(bool grep)
    {
        Put("app.csproj", "<Project />");
        Put("Keep.cs", "needle");
        Put("bin/Built.cs", "needle");
        Put("obj/Generated.cs", "needle");
        Put("web/node_modules/pkg/Lib.cs", "needle");
        Put("scripts/bin/Script.cs", "needle");

        var result = grep
            ? await Run(new GrepTool(), new { pattern = "needle", path = _root })
            : await Run(new GlobTool(), new { pattern = "**/*.cs", path = _root });

        Assert.Contains("Keep.cs", result, StringComparison.Ordinal);
        Assert.Contains("Script.cs", result, StringComparison.Ordinal); // a bin folder that isn't build output
        Assert.DoesNotContain("Built.cs", result, StringComparison.Ordinal);
        Assert.DoesNotContain("Generated.cs", result, StringComparison.Ordinal);
        Assert.DoesNotContain("Lib.cs", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_skipped_folder_is_searched_when_named()
    {
        Put("node_modules/pkg/Lib.js", "needle");

        var result = await Run(new GlobTool(), new { pattern = "node_modules/**/*.js", path = _root });

        Assert.Contains("Lib.js", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Edit_refuses_text_that_appears_more_than_once()
    {
        var path = Put("a.cs", "x = 1;\nx = 1;\n");

        var result = await Run(new EditFileTool(), new { file_path = path, old_string = "x = 1;", new_string = "x = 2;" });

        Assert.Contains("appears 2 times", result, StringComparison.Ordinal);
        Assert.Equal("x = 1;\nx = 1;\n", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Edit_keeps_the_byte_order_mark_and_windows_line_endings()
    {
        var path = Path.Combine(_root, "win.cs");
        await File.WriteAllBytesAsync(path, [0xEF, 0xBB, 0xBF, .. "a\r\nb\r\nc\r\n"u8]);

        await Run(new EditFileTool(), new { file_path = path, old_string = "a\nb", new_string = "a\nB\nb2" });

        byte[] expected = [0xEF, 0xBB, 0xBF, .. "a\r\nB\r\nb2\r\nc\r\n"u8];
        Assert.Equal(expected, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task Edit_leaves_a_file_that_is_not_text_alone()
    {
        var path = Path.Combine(_root, "latin1.txt");
        byte[] bytes = [(byte)'c', (byte)'a', (byte)'f', 0xE9, (byte)'\n'];
        await File.WriteAllBytesAsync(path, bytes);

        var result = await Run(new EditFileTool(), new { file_path = path, old_string = "caf", new_string = "tea" });

        Assert.StartsWith("Error:", result, StringComparison.Ordinal);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Changing_a_script_leaves_it_runnable(bool edit)
    {
        if (OperatingSystem.IsWindows()) return;
        var path = Put("run.sh", "echo one\n");
        var mode = File.GetUnixFileMode(path) | UnixFileMode.UserExecute;
        File.SetUnixFileMode(path, mode);

        if (edit)
            await Run(new EditFileTool(), new { file_path = path, old_string = "one", new_string = "two" });
        else
            await Run(new WriteFileTool(), new { file_path = path, content = "echo two\n" });

        Assert.Equal("echo two\n", await File.ReadAllTextAsync(path));
        Assert.Equal(mode, File.GetUnixFileMode(path));
    }
}
