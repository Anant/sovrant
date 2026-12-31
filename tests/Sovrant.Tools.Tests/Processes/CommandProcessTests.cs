using System.Text.Json;
using Sovrant.Tools.Core;
using Sovrant.Tools.Extended;
using Sovrant.Tools.Processes;
using Sovrant.Tools.Quality;
using Sovrant.Tools.Tasks;

namespace Sovrant.Tools.Tests.Processes;

/// <summary>How commands are started and stopped. The ones that need /bin/bash don't run on Windows.</summary>
public sealed class CommandProcessTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sovrant-proc-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static JsonElement Input(object value) => JsonSerializer.SerializeToElement(value);

    private static Task<string> Bash(string command, int timeout = 20_000) =>
        new BashTool().ExecuteAsync(Input(new { command, timeout }), TestContext.Current.CancellationToken);

    private string Marker => Path.Combine(_dir, "marker");

    [Fact]
    public async Task A_timed_out_command_is_stopped_and_keeps_what_it_said()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs bash.");

        var result = await Bash($"echo started; sleep 3; touch '{Marker}'", timeout: 1000);
        await Task.Delay(3000, TestContext.Current.CancellationToken);

        Assert.Contains("timed out", result, StringComparison.Ordinal);
        Assert.Contains("started", result, StringComparison.Ordinal);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public async Task A_cancelled_command_is_stopped()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs bash.");

        using var cts = new CancellationTokenSource(500);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new BashTool().ExecuteAsync(Input(new { command = $"sleep 3; touch '{Marker}'" }), cts.Token));
        await Task.Delay(3500, TestContext.Current.CancellationToken);

        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public async Task A_program_left_in_the_background_neither_holds_up_the_command_nor_dies()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs bash.");

        var result = await Bash($"(sleep 2; echo later; touch '{Marker}') & echo ready", timeout: 10_000);
        Assert.Contains("ready", result, StringComparison.Ordinal);
        Assert.DoesNotContain("timed out", result, StringComparison.Ordinal);

        await Task.Delay(3000, TestContext.Current.CancellationToken);
        Assert.True(File.Exists(Marker));
    }

    [Fact]
    public async Task A_command_that_waits_for_typing_gets_end_of_input()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs bash.");

        var result = await Bash("read -r answer || echo no-input; cat; echo done", timeout: 5000);

        Assert.Contains("no-input", result, StringComparison.Ordinal);
        Assert.Contains("done", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Long_output_keeps_its_end()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs bash.");

        var result = await Bash("echo FIRST; seq 1 100000; echo LAST; exit 3");

        Assert.Contains("FIRST", result, StringComparison.Ordinal);
        Assert.Contains("LAST", result, StringComparison.Ordinal);
        Assert.Contains("left out", result, StringComparison.Ordinal);
        Assert.Contains("[exit code: 3]", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_temporary_script_is_readable_by_its_owner_only()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix file modes.");

        var result = await Bash("ls -l \"${BASH_SOURCE[0]}\"");

        Assert.Contains("-rw-------", result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("LLM_API_KEY", true)]
    [InlineData("openrouter_api_key", true)]
    [InlineData("SOVRANT_API_TOKEN", true)]
    [InlineData("SOVRANT_TLS_CERT_PASSWORD", true)]
    [InlineData("SOVRANT_TLS_KEY", true)]
    [InlineData("SOVRANT_KEYSTORE_PATH", false)]
    [InlineData("SOVRANT_DB_PATH", false)]
    [InlineData("GITHUB_TOKEN", false)]
    [InlineData("PATH", false)]
    public void Sovrants_own_keys_are_told_apart(string name, bool secret) =>
        Assert.Equal(secret, ChildProcess.IsSovrantSecret(name));

    [Fact]
    public async Task Stopping_a_background_task_stops_what_it_started()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs bash.");

        var registry = new BackgroundTaskRegistry();
        await new TaskCreateTool(registry).ExecuteAsync(
            Input(new { command = $"(sleep 3; touch '{Marker}') & echo started" }), TestContext.Current.CancellationToken);
        var task = Assert.Single(registry.All);
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.Equal(BackgroundTaskStatus.Running, task.Status);

        await new TaskStopTool(registry).ExecuteAsync(Input(new { task_id = task.Id }), TestContext.Current.CancellationToken);
        await Task.Delay(3000, TestContext.Current.CancellationToken);

        Assert.Equal(BackgroundTaskStatus.Cancelled, task.Status);
        Assert.False(File.Exists(Marker));
    }

    [Fact]
    public async Task Verify_runs_in_the_folder_it_checks()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs Unix folder names.");

        var folder = Directory.CreateDirectory(Path.Combine(_dir, "p$(touch PWNED)")).FullName;
        File.WriteAllText(Path.Combine(folder, "package.json"), "{}");
        Directory.CreateDirectory(Path.Combine(folder, ".sovrant"));
        File.WriteAllText(Path.Combine(folder, ".sovrant", "verify.json"), """{"buildCommand":"echo built","skipPhases":["TypeCheck","Lint","Test","SecurityScan"]}""");

        var report = await new VerifyTool().ExecuteAsync(Input(new { path = folder }), TestContext.Current.CancellationToken);

        Assert.DoesNotContain("can't cd", report, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_dir, "PWNED", SearchOption.AllDirectories));
    }

    [Fact]
    public void Output_within_the_limit_is_unchanged()
    {
        var output = new BoundedOutput(10);
        output.Append("abcde");
        output.Append("fghij");

        Assert.Equal("abcdefghij", output.ToString());
    }
}
