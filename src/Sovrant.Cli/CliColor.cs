using Spectre.Console;

namespace Sovrant.Cli;

/// <summary>Color on or off, for <c>--no-color</c> and the <c>NO_COLOR</c> variable.</summary>
internal static class CliColor
{
    /// <summary>False once color is turned off. Codes the program writes itself check this.</summary>
    internal static bool Enabled => AnsiConsole.Profile.Capabilities.ColorSystem != ColorSystem.NoColors;

    /// <summary>Turns color off when the option is given or <c>NO_COLOR</c> is set to anything.</summary>
    internal static void Apply(bool noColorOption, Func<string, string?> env)
    {
        if (noColorOption || !string.IsNullOrEmpty(env("NO_COLOR")))
            AnsiConsole.Profile.Capabilities.ColorSystem = ColorSystem.NoColors;
    }

    /// <summary><paramref name="code"/>, or nothing when color is off.</summary>
    internal static string Code(string code) => Enabled ? code : string.Empty;
}
