using System.Diagnostics;
using System.Text.Json;
using Sovrant.Tools.Core;
using Sovrant.Tools.Extended;

namespace Sovrant.Tools.Tests.Core;

/// <summary>Links, pipes, unreadable folders and other things a real disk holds.</summary>
public sealed class FileToolLinuxTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sovrant-files-").FullName;

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows() && Directory.Exists(P("locked")))
            File.SetUnixFileMode(P("locked"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(_dir, recursive: true);
    }

    private string P(string name) => Path.Combine(_dir, name);

    private static Task<string> Run(ITool tool, object input) =>
        tool.ExecuteAsync(JsonSerializer.SerializeToElement(input), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Editing_through_a_link_changes_the_file_and_keeps_the_link()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating links needs extra rights on Windows.");
        File.WriteAllText(P("real.txt"), "alpha");
        File.CreateSymbolicLink(P("link.txt"), P("real.txt"));

        await Run(new EditFileTool(), new { file_path = P("link.txt"), old_string = "alpha", new_string = "beta" });

        Assert.Equal("beta", File.ReadAllText(P("real.txt")));
        Assert.NotNull(new FileInfo(P("link.txt")).LinkTarget);
    }

    [Fact]
    public async Task Editing_leaves_other_files_alone()
    {
        File.WriteAllText(P("cfg"), "x");
        File.WriteAllText(P("cfg.tmp"), "kept");

        await Run(new EditFileTool(), new { file_path = P("cfg"), old_string = "x", new_string = "y" });

        Assert.Equal("kept", File.ReadAllText(P("cfg.tmp")));
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
    }

    [Fact]
    public async Task A_search_passes_over_a_folder_it_cannot_read()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "Needs Unix file modes and an ordinary user.");
        Directory.CreateDirectory(P("locked"));
        File.WriteAllText(P("a.txt"), "needle");
        if (!OperatingSystem.IsWindows()) // the skip above already covers this; the analyzer cannot see that
            File.SetUnixFileMode(P("locked"), UnixFileMode.None);

        Assert.Contains("a.txt", await Run(new GlobTool(), new { pattern = "**/*.txt", path = _dir }), StringComparison.Ordinal);
        Assert.Contains("a.txt", await Run(new GrepTool(), new { pattern = "needle", path = _dir }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_search_does_not_go_round_a_looping_link()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating links needs extra rights on Windows.");
        Directory.CreateDirectory(P("sub"));
        File.WriteAllText(P("sub/a.txt"), "needle");
        Directory.CreateSymbolicLink(P("sub/loop"), _dir);

        var found = await Run(new GlobTool(), new { pattern = "**/*.txt", path = _dir });

        Assert.Single(found.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task A_search_still_follows_a_link_to_another_folder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating links needs extra rights on Windows.");
        Directory.CreateDirectory(P("project"));
        Directory.CreateDirectory(P("shared"));
        File.WriteAllText(P("shared/a.txt"), "needle");
        Directory.CreateSymbolicLink(P("project/shared"), P("shared"));

        Assert.Contains("a.txt", await Run(new GrepTool(), new { pattern = "needle", path = P("project") }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_named_pipe_is_refused_rather_than_waited_on()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "No named pipes on the file system.");
        using var mkfifo = Process.Start("mkfifo", [P("pipe")]);
        await mkfifo.WaitForExitAsync(TestContext.Current.CancellationToken);
        File.WriteAllText(P("empty"), string.Empty);

        var read = Run(new ReadFileTool(), new { file_path = P("pipe") }).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Contains("pipe", await read, StringComparison.Ordinal);
        Assert.Contains("No matches", await Run(new GrepTool(), new { pattern = "x", path = _dir }), StringComparison.Ordinal);
        Assert.DoesNotContain("Error", await Run(new ReadFileTool(), new { file_path = P("empty") }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_binary_file_is_summarized_and_not_searched()
    {
        File.WriteAllBytes(P("blob.bin"), [0, 1, (byte)'n', (byte)'e', (byte)'e', (byte)'d', (byte)'l', (byte)'e']);

        Assert.Contains("binary file of 8 bytes", await Run(new ReadFileTool(), new { file_path = P("blob.bin") }), StringComparison.Ordinal);
        Assert.Contains("No matches", await Run(new GrepTool(), new { pattern = "needle", path = _dir }), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_large_file_can_be_read_in_parts()
    {
        File.WriteAllLines(P("big.log"), Enumerable.Range(1, 200_000).Select(i => $"line {i} {new string('a', 60)}"));

        Assert.Contains("too large", await Run(new ReadFileTool(), new { file_path = P("big.log") }), StringComparison.Ordinal);
        var part = await Run(new ReadFileTool(), new { file_path = P("big.log"), offset = 100, limit = 2 });

        Assert.Contains("line 100 ", part, StringComparison.Ordinal);
        Assert.Contains("offset=102", part, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_notebook_saved_by_Jupyter_can_be_read()
    {
        File.WriteAllText(P("a.ipynb"), """{"cells":[{"cell_type":"code","source":["import os\n","print(1)"]}]}""");

        var result = await Run(new NotebookEditTool(), new { notebook_path = P("a.ipynb") });

        Assert.Contains("import os\nprint(1)", result, StringComparison.Ordinal);
    }
}
