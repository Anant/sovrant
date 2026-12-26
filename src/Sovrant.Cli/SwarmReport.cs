using System.Globalization;
using System.Text;
using Sovrant.Agents.Swarm;

namespace Sovrant.Cli;

/// <summary>What <c>sovrant swarm</c> prints when the agents are done.</summary>
internal static class SwarmReport
{
    /// <summary>The answer, then how the run went. Plain text: agents write brackets and braces.</summary>
    public static string Format(SwarmResult result, QualityVerdict? verdict)
    {
        var text = new StringBuilder();
        text.AppendLine();
        if (!string.IsNullOrWhiteSpace(result.CombinedOutput))
            text.AppendLine(result.CombinedOutput.TrimEnd()).AppendLine();

        text.AppendLine(CultureInfo.InvariantCulture,
            $"Status: {result.Status} | Tokens: {result.TotalTokensUsed} | Duration: {result.Duration.TotalSeconds:F1}s");

        if (verdict is not null)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Quality Gate: {verdict.Verdict} (score {verdict.Score})");
            if (!string.IsNullOrWhiteSpace(verdict.Feedback))
                text.AppendLine(verdict.Feedback);
        }

        return text.ToString();
    }

    /// <summary>Non-zero when the swarm did not finish every task, so scripts can tell.</summary>
    public static int ExitCode(SwarmResult result) => result.Status == SwarmStatus.Completed ? 0 : 1;
}
