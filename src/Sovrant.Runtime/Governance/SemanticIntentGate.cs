using System.Text.RegularExpressions;
using Sovrant.Api.Routing;

namespace Sovrant.Runtime.Governance;

/// <summary>
/// Phase 59a — default <see cref="IIntentGate"/> implementation. Wraps the
/// existing <see cref="IntentClassifier"/> from Sovrant.Api and adds:
/// <list type="bullet">
///   <item>Tools on offer for every message except small talk.</item>
///   <item>Clarification flow for ambiguous short inputs (the "test" fix).</item>
/// </list>
/// No LLM call — purely rule-based for speed.
/// </summary>
public sealed partial class SemanticIntentGate : IIntentGate
{
    /// <summary>Minimum message length below which ambiguous inputs trigger clarification.</summary>
    private const int ShortMessageThreshold = 20;

    /// <summary>
    /// Single-word inputs that are commonly ambiguous — they look like tool
    /// keywords but are just as likely conversational or unclear.
    /// </summary>
    private static readonly HashSet<string> AmbiguousShortInputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "test", "run", "check", "build", "clean", "fix", "go",
        "start", "stop", "try", "do", "help", "ok", "yes", "no",
        "done", "next", "again", "more", "show", "open",
    };

    /// <summary>A greeting, thanks or acknowledgement and nothing else: the one case where tools are left out.</summary>
    [GeneratedRegex(@"^(?:(?:hi|hello|hey|hiya|howdy|thanks|thank you|thx|cheers|great|cool|nice|awesome|perfect|ok|okay|got it|bye|goodbye|see you|good (?:morning|afternoon|evening|night|job|work)|how are you(?: doing)?(?: today)?|there|so much|very much|sovrant)(?![\w])[\s,.!?:)-]*)+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SmallTalkPattern();

    [GeneratedRegex(@"[\\/][\w.]+\.\w{1,5}\b", RegexOptions.Compiled)]
    private static partial Regex FilePathPattern();

    /// <inheritdoc/>
    public Task<IntentGateResult> ClassifyAsync(
        string message,
        int conversationDepth = 0,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        // Empty or whitespace-only → conversational, no tools.
        if (string.IsNullOrWhiteSpace(message))
        {
            return Task.FromResult(new IntentGateResult(
                Intent: IntentClass.Conversation,
                Confidence: 1.0f,
                RequiresTools: false,
                NeedsClarification: false,
                SuggestedClarification: null));
        }

        var classification = IntentClassifier.Classify(message, conversationDepth);
        var trimmed = message.Trim();
        var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var isSingleWord = words.Length == 1;
        var isShort = trimmed.Length < ShortMessageThreshold;

        // ── Clarification check ────────────────────────────────────────
        // Single-word or very short ambiguous inputs with no conversation
        // context should trigger a clarification prompt rather than blindly
        // exposing tools.
        if (isShort && NeedsClarificationCheck(trimmed, isSingleWord, conversationDepth, classification))
        {
            var clarification = BuildClarification(trimmed);
            return Task.FromResult(new IntentGateResult(
                Intent: classification.Intent,
                Confidence: classification.Complexity,
                RequiresTools: false,
                NeedsClarification: true,
                SuggestedClarification: clarification));
        }

        // Offer tools for everything except small talk. Guessing from keywords which requests
        // need them left plain ones ("What is in notes.txt?") with no way to do the work.
        var requiresTools = !SmallTalkPattern().IsMatch(trimmed);

        return Task.FromResult(new IntentGateResult(
            Intent: classification.Intent,
            Confidence: classification.Complexity,
            RequiresTools: requiresTools,
            NeedsClarification: false,
            SuggestedClarification: null,
            Narration: NarrateIntent(classification.Intent)));
    }

    private static string? NarrateIntent(IntentClass intent) => intent switch
    {
        IntentClass.Conversation => null,
        IntentClass.CodeGeneration => "I'll write that code for you",
        IntentClass.CodeEdit => "I'll make those code changes",
        IntentClass.CodeReview => "I'll review the code",
        IntentClass.Refactor => "I'll refactor that",
        IntentClass.Debugging => "I'll investigate and fix that",
        IntentClass.TestGeneration => "I'll write tests for that",
        IntentClass.DocGeneration => "I'll create that document",
        IntentClass.SpecDrafting => "I'll draft that spec",
        IntentClass.ReportGeneration => "I'll generate that report",
        IntentClass.FileRead => "I'll read and analyze those files",
        IntentClass.FileSearch => "I'll search for those files",
        IntentClass.FileManage => "I'll manage those files",
        IntentClass.ShellExec => "I'll run that command",
        IntentClass.EnvConfig => "I'll configure that",
        IntentClass.GitOps => "I'll handle that git operation",
        IntentClass.Explain => "I'll explain that",
        IntentClass.Compare => "I'll compare those for you",
        IntentClass.Planning => "I'll help you plan that",
        IntentClass.Research => "I'll research that for you",
        _ => "I'll take care of that",
    };

    /// <summary>
    /// Determines whether a short message needs clarification.
    /// </summary>
    private static bool NeedsClarificationCheck(
        string trimmed,
        bool isSingleWord,
        int conversationDepth,
        IntentClassification classification)
    {
        // If the user is deep into a conversation, short messages are
        // likely follow-ups — don't ask for clarification.
        if (conversationDepth > 2)
            return false;

        // Single-word ambiguous inputs always need clarification at conversation start.
        if (isSingleWord && AmbiguousShortInputs.Contains(trimmed))
            return true;

        // Short messages that the intent classifier maps to Conversation
        // with low complexity are likely genuinely conversational — no
        // clarification needed (e.g. "hello", "thanks").
        if (classification.Intent == IntentClass.Conversation)
            return false;

        // Short messages with a file path are likely tool requests.
        if (FilePathPattern().IsMatch(trimmed))
            return false;

        // Other short messages that classified as tool-requiring but with
        // very low complexity might be ambiguous.
        if (classification.Complexity < 0.15f && isSingleWord)
            return true;

        return false;
    }

    /// <summary>
    /// Builds a contextual clarification question for the ambiguous input.
    /// </summary>
    private static string BuildClarification(string input)
    {
#pragma warning disable CA1308 // UseToUpperInvariant — switch matching is lowercase by convention
        var lower = input.ToLowerInvariant();
#pragma warning restore CA1308
        return lower switch
        {
            "test" => "Did you mean to run tests, create a test file, or were you just testing the chat?",
            "run" => "What would you like me to run? A command, a script, or tests?",
            "build" => "Would you like me to run a build command, or are you asking about the build process?",
            "fix" => "What would you like me to fix? Please describe the issue.",
            "check" => "What would you like me to check? A file, tests, or something else?",
            "clean" => "Would you like me to clean build artifacts, or something else?",
            "start" => "What would you like me to start? A server, a process, or something else?",
            "stop" => "What would you like me to stop?",
            "show" => "What would you like me to show you?",
            "open" => "What would you like me to open?",
            _ => $"Could you provide more detail about what you'd like me to do with \"{input}\"?",
        };
    }
}
