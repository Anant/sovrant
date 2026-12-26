using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sovrant.Api.Types;

namespace Sovrant.Runtime.Conversation;

// Reading one reply from the model: text is passed on as it arrives, tool calls are collected.
public sealed partial class ConversationRuntime
{
    private const int MaxReplyAttempts = 3;
    private static readonly int[] s_retryDelaysMs = [1000, 2000, 4000];

    /// <summary>The model's reply had no content at all (no text, no tool calls, no output tokens).</summary>
    internal const string EmptyResponseError =
        "The model returned an empty response. This often happens when a free model is busy; please try again.";

    internal const string ProviderTooSlowError = "The provider took too long to answer.";
    internal const string ConnectionLostError = "The connection to the provider was lost before the reply was finished.";

    /// <summary>
    /// Streams one reply. Text is yielded as it arrives and everything else is collected in <paramref name="reply"/>.
    /// Passing errors are retried, but only while nothing has been shown: a retry after that would repeat the text.
    /// Never throws for a provider failure or for cancellation; <paramref name="reply"/> says how it ended.
    /// </summary>
    private async IAsyncEnumerable<RuntimeEvent> StreamReplyAsync(
        Sovrant.Api.Providers.ILlmProvider provider,
        MessagesRequest request,
        ModelReply reply,
        [EnumeratorCancellation] CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            await foreach (var text in ReadReplyAsync(provider, request, reply, ct).ConfigureAwait(false))
                yield return new RuntimeEvent.TextChunk(text);

            if (reply.Success || reply.Cancelled)
                yield break;

            if (!reply.Retryable || reply.HasText || attempt == MaxReplyAttempts)
            {
                yield return new RuntimeEvent.RuntimeError(FormatProviderError(reply.Error!, provider.Name, request.Model));
                yield break;
            }

            var delayMs = s_retryDelaysMs[attempt - 1];
            LogRetry(_logger, attempt, MaxReplyAttempts, reply.Error!, delayMs);
            try
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                reply.Cancelled = true;
            }
            if (reply.Cancelled)
                yield break;
            reply.Reset();
        }
    }

    /// <summary>One attempt at a reply. Yields the text as it arrives and fills in <paramref name="reply"/>.</summary>
    private async IAsyncEnumerable<string> ReadReplyAsync(
        Sovrant.Api.Providers.ILlmProvider provider,
        MessagesRequest request,
        ModelReply reply,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var events = provider.StreamAsync(request, ct).GetAsyncEnumerator(ct);
        await using (events.ConfigureAwait(false))
        {
            while (true)
            {
                // Only reading the next event is guarded: a method can't yield from inside try/catch.
                var more = false;
                try
                {
                    more = await events.MoveNextAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    reply.Cancelled = true;
                }
                catch (OperationCanceledException)
                {
                    reply.Fail(ProviderTooSlowError, retryable: false);
                }
                catch (HttpRequestException ex)
                {
                    reply.Fail(ex.Message, ex.StatusCode is { } status ? IsPassing(status) : IsRetryableError(ex.Message));
                }
                catch (IOException ex)
                {
                    reply.Fail($"{ConnectionLostError} ({ex.Message})", retryable: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or JsonException)
                {
                    reply.Fail(ex.Message, IsRetryableError(ex.Message));
                }

                if (!more)
                    break;
                if (reply.Add(events.Current) is { Length: > 0 } text)
                    yield return text;
            }
        }

        // A call that "succeeds" with no text, no tool calls and no output tokens is a failed
        // reply (seen with busy :free models), not an answer. Surface it as a retryable error
        // instead of ending the turn silently, which looked like the prompt was ignored.
        if (reply is { Success: true, Cancelled: false, IsEmpty: true })
            reply.Fail(EmptyResponseError, retryable: true);

        if (reply.Error is { } error)
            LogRequestFailed(_logger, error);
    }

    private static bool IsPassing(HttpStatusCode status) =>
        status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)status >= 500;

    /// <summary>
    /// Whether an error is worth trying again. Status codes count only where an error reports one ("API error 503",
    /// "error 429:"), so a message that happens to hold such a number ("maximum is 500 tokens") isn't sent three times.
    /// </summary>
    internal static bool IsRetryableError(string message) =>
        StatusInError().IsMatch(message) ||
        message.Contains("Provider returned error", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("too many requests", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\b(error|status|status code|code|http)\b\W{0,3}(429|5\d\d)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StatusInError();

    /// <summary>What a model sent back for one request.</summary>
    private sealed class ModelReply
    {
        private readonly SortedDictionary<int, StringBuilder> _text = [];
        private readonly SortedDictionary<int, (string Id, string Name, StringBuilder Input)> _tools = [];

        public string? Error { get; private set; }
        public bool Retryable { get; private set; }
        public bool Success => Error is null;
        public bool Cancelled { get; set; }
        public string StopReason { get; private set; } = "end_turn";
        /// <summary>Everything sent, cached or not.</summary>
        public int InputTokens { get; private set; }
        public int CacheReadTokens { get; private set; }
        public int CacheWriteTokens { get; private set; }
        public int OutputTokens { get; private set; }

        public bool HasText => _text.Values.Any(t => t.Length > 0);
        public bool IsEmpty => !HasText && _tools.Count == 0 && OutputTokens == 0;
        public string Text => string.Concat(_text.Values);

        /// <summary>The tool calls in order. Some providers send no id; results are matched by id, so those get one.</summary>
        public List<ToolCall> ToolCalls() =>
            _tools.Values.Select(t => ToolCall.Parse(t.Id.Length > 0 ? t.Id : $"call_{Guid.NewGuid():N}", t.Name, t.Input.ToString(), cutOff: StopReason == "max_tokens")).ToList();

        /// <summary>Takes in one event; returns the text it added, if any.</summary>
        public string? Add(StreamEvent ev)
        {
            switch (ev)
            {
                case StreamEvent.MessageStart { Message.Usage: { } start }:
                    TakeInput(start);
                    break;
                case StreamEvent.ContentBlockStart { Index: var index, ContentBlock: OutputContentBlock.ToolUseBlock tool }:
                    _tools[index] = (tool.Id, tool.Name, new StringBuilder());
                    break;
                case StreamEvent.ContentBlockDelta { Index: var index, Delta: ContentBlockDelta.TextDelta delta }:
                    if (!_text.TryGetValue(index, out var text))
                        _text[index] = text = new StringBuilder();
                    text.Append(delta.Text);
                    return delta.Text;
                case StreamEvent.ContentBlockDelta { Index: var index, Delta: ContentBlockDelta.InputJsonDelta json }:
                    if (_tools.TryGetValue(index, out var entry))
                        entry.Input.Append(json.PartialJson);
                    break;
                case StreamEvent.MessageDelta { Delta.StopReason: var stop, Usage: var usage }:
                    StopReason = stop ?? StopReason;
                    TakeInput(usage); // OpenAI reports input tokens here, not at the start
                    OutputTokens = usage.OutputTokens;
                    break;
            }
            return null;
        }

        private void TakeInput(Usage usage)
        {
            if (usage.PromptTokens <= 0) return;
            (InputTokens, CacheReadTokens, CacheWriteTokens) = (usage.PromptTokens, usage.CacheReadInputTokens, usage.CacheCreationInputTokens);
        }

        public void Fail(string error, bool retryable) => (Error, Retryable) = (error, retryable);

        public void Reset()
        {
            _text.Clear();
            _tools.Clear();
            (Error, Retryable, StopReason, InputTokens, OutputTokens) = (null, false, "end_turn", 0, 0);
            (CacheReadTokens, CacheWriteTokens) = (0, 0);
        }
    }

    /// <summary>A tool call the model asked for. <paramref name="Problem"/> is set when its input could not be read.</summary>
    private sealed record ToolCall(string Id, string Name, JsonElement Input, string? Problem)
    {
        private static readonly JsonElement s_noInput = JsonElement.Parse("{}");

        public static ToolCall Parse(string id, string name, string json, bool cutOff)
        {
            if (string.IsNullOrWhiteSpace(json) && !cutOff)
                return new ToolCall(id, name, s_noInput, null);
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    return new ToolCall(id, name, doc.RootElement.Clone(), null);
            }
            catch (JsonException)
            {
                // Reported to the model below.
            }
            return new ToolCall(id, name, s_noInput,
                $"'{name}' was not run: its input was cut off or was not valid JSON. Send the call again with complete input. " +
                "If the input is long, split the work into smaller calls.");
        }

        /// <summary>The same call with the same input, whatever its id.</summary>
        public string Key => $"{Name}|{Input.GetRawText()}";
    }

    /// <summary>What one turn keeps from round to round.</summary>
    private sealed class TurnState(
        string userMessage, InputMessage requestMessage, string folderNote, TurnUsage usage,
        System.Diagnostics.Stopwatch stopwatch, ExecutionContext? flow, CancellationToken originalCt)
    {
        public string UserMessage { get; } = userMessage;
        public InputMessage RequestMessage { get; } = requestMessage;
        public bool HasFiles { get; init; }
        public string FolderNote { get; } = folderNote;
        public TurnUsage Usage { get; } = usage;
        public System.Diagnostics.Stopwatch Stopwatch { get; } = stopwatch;

        /// <summary>The flow in which the turn's async-local scopes are set; tools run in it.</summary>
        public ExecutionContext? Flow { get; } = flow;

        /// <summary>The person's Stop, without the turn's own time limits.</summary>
        public CancellationToken OriginalCt { get; } = originalCt;

        public int Round { get; set; }

        /// <summary>Phase 165: how many rounds of tools this reply may use, and the time it has.</summary>
        public int MaxRounds { get; set; }
        public RunDeadline? Deadline { get; init; }

        /// <summary>Phase 165: the folder the reply works in, its instructions and what the model is told about them.</summary>
        public Folders.WorkingFolder? Working { get; init; }
        public Folders.FolderInstructions? Instructions { get; init; }
        public string WorkNote { get; init; } = string.Empty;
        public string LibraryNote { get; init; } = string.Empty;

        /// <summary>Phase 165: whether changed code is built and tested, also without a change when asked.</summary>
        public bool CheckChanges { get; init; }
        public bool ForceChecks { get; set; }
        public int CheckAttempts { get; set; }
        public string? CheckFailure { get; set; }

        /// <summary>What the person reads between the answer and the one after the fix.</summary>
        public string? CheckNote { get; set; }

        /// <summary>Set while a check runs.</summary>
        public Checks.CommandRun? CheckRun { get; set; }
        public bool Ended { get; set; }
        public bool TimedOut { get; set; }

        /// <summary>The tools the last reply asked for, and the results of those that ran, in the same order.</summary>
        public List<ToolCall> ToolCalls { get; set; } = [];
        public List<(string Output, bool IsError)> Results { get; } = [];
        public string? RepeatedFailure { get; set; }

        /// <summary>Phase 116 G: chosen in the first round and used for the whole turn.</summary>
        public IReadOnlySet<string>? McpToolFilter { get; set; }

        /// <summary>Chosen in the first round and sent with every request of the turn.</summary>
        public string? KnowledgeAddendum { get; set; }

        /// <summary>What the last round of tools did, to notice a model that keeps asking for the same thing.</summary>
        public string LastRound { get; set; } = string.Empty;
        public int SameRounds { get; set; }
        public Dictionary<string, string> LastErrors { get; } = new(StringComparer.Ordinal);

        public bool TextShown { get; set; }
        public bool SeparateText { get; set; }

        /// <summary>Set when the model has to finish without more tools; says why.</summary>
        public string? FinishNow { get; set; }
    }

    /// <summary>Tokens used by a turn, over all its requests.</summary>
    private sealed class TurnUsage
    {
        public int InputTokens { get; private set; }
        public int OutputTokens { get; private set; }
        public int CacheReadTokens { get; private set; }
        public int CacheWriteTokens { get; private set; }
        public bool Recorded { get; set; }

        /// <summary>The turn ended with an answer, so nothing has to be noted about work cut short.</summary>
        public bool Answered { get; set; }

        private int _savedInput, _savedOutput;

        public void Add(ModelReply reply)
        {
            InputTokens += reply.InputTokens;
            OutputTokens += reply.OutputTokens;
            CacheReadTokens += reply.CacheReadTokens;
            CacheWriteTokens += reply.CacheWriteTokens;
        }

        /// <summary>
        /// The tokens not saved with a message yet. Replies that only call tools save no message, so theirs go with the next one.
        /// </summary>
        public (int Input, int Output) TakeUnsaved()
        {
            var unsaved = (InputTokens - _savedInput, OutputTokens - _savedOutput);
            (_savedInput, _savedOutput) = (InputTokens, OutputTokens);
            return unsaved;
        }
    }
}
