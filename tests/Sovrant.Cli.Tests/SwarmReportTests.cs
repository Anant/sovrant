using Sovrant.Agents.Swarm;

namespace Sovrant.Cli.Tests;

public sealed class SwarmReportTests
{
    [Fact]
    public void Shows_what_the_agents_wrote_as_it_is()
    {
        var text = SwarmReport.Format(Result(SwarmStatus.Completed, "## task-01\nvar a = new { [x] };"), null);

        Assert.Contains("var a = new { [x] };", text, StringComparison.Ordinal);
        Assert.Contains("Status: Completed", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Quality Gate", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Says_why_the_quality_gate_decided()
    {
        var text = SwarmReport.Format(Result(SwarmStatus.Completed, "done"), new QualityVerdict(4, "needs_revision", "No tests."));

        Assert.Contains("Quality Gate: needs_revision (score 4)", text, StringComparison.Ordinal);
        Assert.Contains("No tests.", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SwarmStatus.Completed, 0)]
    [InlineData(SwarmStatus.Failed, 1)]
    public void An_unfinished_swarm_fails_the_command(SwarmStatus status, int exitCode) =>
        Assert.Equal(exitCode, SwarmReport.ExitCode(Result(status, string.Empty)));

    private static SwarmResult Result(SwarmStatus status, string output) =>
        new() { SwarmId = "swarm-1", Status = status, Tasks = [], CombinedOutput = output };
}
