using Spectre.Console;

namespace Sovrant.Cli;

/// <summary>Turns the command line's failures into a sentence and a non-zero exit code.</summary>
internal static class CliFailures
{
    /// <summary>Reports an error no command handled: its message, without the stack trace.</summary>
    /// <returns>The exit code.</returns>
    internal static int Report(Exception ex, TextWriter error, bool withDetail)
    {
        // Ctrl+C is the person stopping the command, not a fault.
        if (ex is OperationCanceledException { InnerException: not TimeoutException })
            return 130;

        error.WriteLine(withDetail ? ex.ToString() : $"Error: {ex.Message}");
        return 1;
    }

    /// <summary>
    /// False, having said what to do instead, when there is no terminal to ask at (a script or a pipe).
    /// </summary>
    internal static bool CanAsk(string instead)
    {
        if (!Console.IsInputRedirected && AnsiConsole.Profile.Capabilities.Interactive)
            return true;

        Console.Error.WriteLine($"There's no terminal to ask at. {instead}");
        Environment.ExitCode = 1;
        return false;
    }
}
