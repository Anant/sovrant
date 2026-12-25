using System.Text.RegularExpressions;
using Sovrant.Runtime.Checks;

namespace Sovrant.Tools.Quality;

/// <summary>
/// The build and test commands for a folder (Phase 165): what <c>.sovrant/verify.json</c> says, else what the
/// folder's instructions say, else the usual ones for the kind of project.
/// </summary>
internal sealed partial class CheckPlanner : ICheckPlanner
{
    // Only commands that build or test, and nothing that chains, redirects or substitutes.
    [GeneratedRegex(@"^(?:dotnet (?:build|test)|npm (?:run build|run test|test)|pnpm (?:run )?(?:build|test)|yarn (?:run )?(?:build|test)|go (?:build|test)|cargo (?:build|test)|make (?:build|test)|pytest|python3? -m pytest|mvn (?:compile|test|package)|(?:\./)?gradlew? (?:build|test))(?: [\w./\\:=@-]+)*$")]
    private static partial Regex Command();

    [GeneratedRegex(@"`([^`\r\n]+)`|^[ \t]*(?:\$ )?([^`\r\n]+?)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex CodeOrLine();

    // The same commands where they stand in a sentence, without arguments.
    [GeneratedRegex(@"(?<![\w-])(?:dotnet (?:build|test)|npm (?:run build|run test|test)|pnpm (?:build|test)|yarn (?:build|test)|go build \./\.\.\.|go test \./\.\.\.|cargo (?:build|test)|make (?:build|test)|pytest)(?![\w-])")]
    private static partial Regex InSentence();

    public IReadOnlyList<CheckStep> Plan(string folder, string? instructions)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var config = VerificationConfig.Load(folder);
        var (build, test) = FromText(instructions ?? string.Empty);
        var type = Directory.Exists(folder) ? ProjectDetector.Detect(folder) : ProjectDetector.ProjectType.Unknown;

        List<CheckStep> steps = [];
        Add(VerificationPhase.Build, "Build", config.BuildCommand ?? build ?? Usual(type, folder, "build"));
        Add(VerificationPhase.Test, "Tests", config.TestCommand ?? test ?? Usual(type, folder, "test"));
        return steps;

        void Add(VerificationPhase phase, string label, string? command)
        {
            if (!config.ShouldSkip(phase) && !string.IsNullOrWhiteSpace(command))
                steps.Add(new CheckStep(label, command.Trim()));
        }
    }

    private static string? Usual(ProjectDetector.ProjectType type, string folder, string script)
    {
        // npm fails for a script the project doesn't have, which says nothing about the change.
        if (type == ProjectDetector.ProjectType.Node && !HasScript(folder, script))
            return null;
        return script == "build" ? ProjectDetector.DefaultBuildCommand(type) : ProjectDetector.DefaultTestCommand(type);
    }

    private static bool HasScript(string folder, string name)
    {
        try
        {
            using var package = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "package.json")));
            return package.RootElement.TryGetProperty("scripts", out var scripts) && scripts.TryGetProperty(name, out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private static (string? Build, string? Test) FromText(string text)
    {
        // A command written as code or on its own line, with its arguments; else one named in a sentence.
        var written = CodeOrLine().Matches(text)
            .Select(m => (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim())
            .Where(c => Command().IsMatch(c))
            .Concat(InSentence().Matches(text).Select(m => m.Value))
            .ToList();
        return (written.FirstOrDefault(c => !IsTest(c)), written.FirstOrDefault(IsTest));
    }

    private static bool IsTest(string command) => command.Contains("test", StringComparison.Ordinal);
}
