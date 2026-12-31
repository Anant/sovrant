using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sovrant.Api.Auth;
using Sovrant.Api.Capabilities;
using Sovrant.Api.Config;
using Sovrant.Api.Errors;
using Sovrant.Api.OpenAi;
using Sovrant.Api.Types;

namespace Sovrant.Api.Providers;

/// <summary>LLM provider for any OpenAI-compatible chat completions endpoint.</summary>
public class OpenAiCompatProvider : ILlmProvider
{
    private readonly HttpClient _http;
    private readonly IAuthProvider _auth;
    private readonly ILogger _logger;
    private readonly WebSearchOptions? _webSearch;
    private readonly IModelCapabilityRegistry? _capabilities;
    private readonly bool _hasBraveKey;
    private readonly bool _hasFirecrawlKey;

    private static readonly Action<ILogger, Exception?> _logHttpError =
        LoggerMessage.Define(LogLevel.Error, new EventId(1, "HttpError"), "HTTP error calling OpenAI-compat provider.");
    private static readonly Action<ILogger, Exception?> _logJsonError =
        LoggerMessage.Define(LogLevel.Error, new EventId(2, "JsonError"), "JSON error parsing OpenAI-compat response.");
    private static readonly Action<ILogger, Exception?> _logIoError =
        LoggerMessage.Define(LogLevel.Error, new EventId(3, "IoError"), "IO error reading OpenAI-compat response.");
    private static readonly Action<ILogger, string, Exception?> _logSseSkip =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(4, "SseSkip"), "Skipping unparseable SSE data: '{Data}'.");

    /// <summary>
    /// Initializes a new instance with the dependencies required for the
    /// centralised <see cref="NativeWebSearchInjector"/> decision. When any
    /// of the optional arguments is <see langword="null"/> native injection
    /// is disabled and the provider behaves like the legacy ctor.
    /// </summary>
    public OpenAiCompatProvider(
        HttpClient http,
        IAuthProvider auth,
        ILogger logger,
        WebSearchOptions? webSearch = null,
        IModelCapabilityRegistry? capabilities = null,
        CredentialConfig? credentials = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(auth);
        ArgumentNullException.ThrowIfNull(logger);
        _http = http;
        _auth = auth;
        _logger = logger;
        _webSearch = webSearch;
        _capabilities = capabilities;
        _hasBraveKey = !string.IsNullOrWhiteSpace(credentials?.BraveApiKey);
        _hasFirecrawlKey = !string.IsNullOrWhiteSpace(credentials?.FirecrawlApiKey);
    }

    /// <inheritdoc/>
    public virtual string Name => "openai-compat";

    /// <inheritdoc/>
    public Uri BaseUrl =>
        (_auth is IBaseUrlOverride { BaseUrl: { } ov } ? ov : _http.BaseAddress)
        ?? new Uri("about:blank");

    /// <inheritdoc/>
    public async Task<Result<MessageResponse>> SendAsync(MessagesRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        try
        {
            var (plan, dialect) = ResolvePlanAndDialect(req);
            var openAiReq = FormatConverter.ToOpenAi(req with { Stream = false }, plan, dialect);
            using var httpReq = await BuildRequestAsync(openAiReq, ct).ConfigureAwait(false);
            using var response = await _http.SendAsync(httpReq, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Result<MessageResponse>.Fail(await ParseErrorAsync(response, ct).ConfigureAwait(false));
            }
            var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var result = await JsonSerializer.DeserializeAsync(
                    stream, SovrantJsonContext.Default.OpenAiChatResponse, ct).ConfigureAwait(false);
                if (result is null)
                {
                    return Result<MessageResponse>.Fail(ApiError.Json(new JsonException("Null OpenAI response.")));
                }
                return Result<MessageResponse>.Ok(FormatConverter.FromOpenAi(result));
            }
        }
        catch (HttpRequestException ex) { _logHttpError(_logger, ex); return Result<MessageResponse>.Fail(ApiError.Http(ex)); }
        catch (JsonException ex) { _logJsonError(_logger, ex); return Result<MessageResponse>.Fail(ApiError.Json(ex)); }
        catch (IOException ex) { _logIoError(_logger, ex); return Result<MessageResponse>.Fail(ApiError.IoError(ex)); }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<StreamEvent> StreamAsync(
        MessagesRequest req,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (plan, dialect) = ResolvePlanAndDialect(req);
        var openAiReq = FormatConverter.ToOpenAi(req with { Stream = true }, plan, dialect);
        using var httpReq = await BuildRequestAsync(openAiReq, ct).ConfigureAwait(false);
        using var response = await _http.SendAsync(httpReq, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var err = await ParseErrorAsync(response, ct).ConfigureAwait(false);
            throw new InvalidOperationException(err.Message);
        }

        var responseStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (responseStream.ConfigureAwait(false))
        {
            // One entry per tool call, in order. The position in this list is the call's block index: some providers
            // send every call of a reply with index 0, so a new id at a known index is a new call.
            var toolIds = new List<string>();
            var callAtIndex = new Dictionary<int, int>();
            bool sentMessageStart = false;
            bool sentTextBlockStart = false;
            const int textBlockIndex = 0;

            // Captured at finish_reason; usage arrives in a separate trailing chunk when
            // stream_options.include_usage=true (OpenAI sends usage AFTER finish_reason).
            string? capturedStopReason = null;
            OpenAiUsage? capturedUsage = null;
            var sawDone = false;

            await foreach (var item in SseParser.Create(responseStream).EnumerateAsync(ct).ConfigureAwait(false))
            {
                sawDone |= item.Data is "[DONE]";
                if (item.Data is "[DONE]" or "") continue;

                // OpenRouter (and other OpenAI-compatible gateways) can answer HTTP 200 and then
                // report the real failure inside the stream, e.g. a rate-limited or busy upstream
                // for a :free model. Without this the chunk had no choices, was skipped, and the
                // turn "completed" silently with an empty answer.
                if (TryReadStreamError(item.Data) is { } streamError)
                    throw new InvalidOperationException(streamError);

                OpenAiSseChunk? chunk = null;
                try { chunk = JsonSerializer.Deserialize(item.Data, SovrantJsonContext.Default.OpenAiSseChunk); }
                catch (JsonException ex) { _logSseSkip(_logger, item.Data, ex); continue; }
                if (chunk is null) continue;

                // Capture usage from whichever chunk carries it (the trailing usage-only chunk).
                if (chunk.Usage is not null)
                    capturedUsage = chunk.Usage;

                var choice = chunk.Choices is { Count: > 0 } ? chunk.Choices[0] : null;

                if (!sentMessageStart)
                {
                    var placeholder = new MessageResponse(
                        chunk.Id, "message", "assistant", [], chunk.Model ?? req.Model, new Usage(0));
                    yield return new StreamEvent.MessageStart(placeholder);
                    sentMessageStart = true;
                }

                // The finish reason can come without a delta.
                var delta = choice?.Delta;

                if (delta?.Content is { Length: > 0 } text)
                {
                    if (!sentTextBlockStart)
                    {
                        yield return new StreamEvent.ContentBlockStart(textBlockIndex, new OutputContentBlock.TextBlock(""));
                        sentTextBlockStart = true;
                    }
                    yield return new StreamEvent.ContentBlockDelta(textBlockIndex, new ContentBlockDelta.TextDelta(text));
                }

                foreach (var tc in delta?.ToolCalls ?? [])
                {
                    var known = callAtIndex.TryGetValue(tc.Index, out var call);
                    if (!known || (tc.Id is { Length: > 0 } id && tc.Function?.Name is { Length: > 0 } && toolIds[call] != id))
                    {
                        call = callAtIndex[tc.Index] = toolIds.Count;
                        toolIds.Add(tc.Id ?? string.Empty);
                        yield return new StreamEvent.ContentBlockStart(textBlockIndex + 1 + call,
                            new OutputContentBlock.ToolUseBlock(toolIds[call], tc.Function?.Name ?? string.Empty, default));
                    }
                    if (tc.Function?.Arguments is { } args)
                        yield return new StreamEvent.ContentBlockDelta(textBlockIndex + 1 + call, new ContentBlockDelta.InputJsonDelta(args));
                }

                if (choice?.FinishReason is not null)
                {
                    if (sentTextBlockStart)
                        yield return new StreamEvent.ContentBlockStop(textBlockIndex);
                    for (var i = 0; i < toolIds.Count; i++)
                        yield return new StreamEvent.ContentBlockStop(textBlockIndex + 1 + i);

                    capturedStopReason = choice.FinishReason switch
                    {
                        "stop" => "end_turn",
                        "tool_calls" => "tool_use",
                        "length" => "max_tokens",
                        var r => r
                    };
                    // Do NOT yield break — OpenAI sends a trailing usage-only chunk after finish_reason.
                    // MessageDelta + MessageStop are emitted after the loop once usage has been captured.
                }
            }

            // A connection that drops can look like an ordinary end of the stream. Servers mark the real end in at least one of these ways.
            if (sentMessageStart && !sawDone && capturedStopReason is null && capturedUsage is null)
                throw new IOException(StreamEndedEarly);

            // Emit final events after the stream ends (usage arrives in trailing chunk).
            if (sentMessageStart)
            {
                var usage = FormatConverter.ToUsage(capturedUsage);
                yield return new StreamEvent.MessageDelta(new MessageDelta(capturedStopReason, null), usage);
                yield return new StreamEvent.MessageStop();
            }
        }
    }

    internal const string StreamEndedEarly = "the stream ended early";

    /// <summary>Builds the HTTP request to the OpenAI-compat endpoint.</summary>
    private protected virtual async Task<HttpRequestMessage> BuildRequestAsync(OpenAiChatRequest openAiReq, CancellationToken ct)
    {
        var apiKey = await _auth.GetAuthHeaderAsync(ct).ConfigureAwait(false);

        // Detect direct OpenAI API — it requires max_completion_tokens for all models
        // and rejects the deprecated max_tokens parameter.
        var effectiveBase = (_auth is Auth.IBaseUrlOverride { BaseUrl: { } ov } ? ov : _http.BaseAddress)?.ToString() ?? string.Empty;
        if (IsDirectOpenAi(effectiveBase) && openAiReq.MaxTokens is { } maxTok)
        {
            openAiReq = openAiReq with { MaxTokens = null, MaxCompletionTokens = maxTok };
        }

        var json = JsonSerializer.Serialize(openAiReq, SovrantJsonContext.Default.OpenAiChatRequest);
        if (OpenAiDialectResolver.Resolve(effectiveBase) == OpenAiDialect.OpenRouter)
            json = PromptCacheMarker.ForOpenRouter(json, openAiReq.Model);

        // Use override base URL if available (desktop hot-swap), otherwise fall back to HttpClient.BaseAddress.
        Uri requestUri;
        if (_auth is Auth.IBaseUrlOverride { BaseUrl: { } overrideBase })
        {
            var baseStr = overrideBase.ToString();
            if (!baseStr.EndsWith('/', StringComparison.Ordinal)) baseStr += "/";
            requestUri = new Uri(new Uri(baseStr), "chat/completions");
        }
        else
        {
            requestUri = new Uri("chat/completions", UriKind.Relative);
        }

        var httpReq = new HttpRequestMessage(HttpMethod.Post, requestUri)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(apiKey))
        {
            httpReq.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
        }
        return httpReq;
    }

    /// <summary>
    /// Reads an <c>{"error": {...}}</c> object sent inside an SSE stream and formats it the way the
    /// runtime's retry logic recognises ("Provider returned error 429: ..."), or returns null.
    /// </summary>
    internal static string? TryReadStreamError(string data)
    {
        if (!data.Contains("\"error\"", StringComparison.Ordinal))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(data);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("error", out var err)
                || err.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                return null;

            if (err.ValueKind == JsonValueKind.String)
                return $"Provider returned error: {err.GetString()}";

            var code = err.TryGetProperty("code", out var c) ? c.ToString() : null;
            var message = err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
            // OpenRouter puts the upstream provider's own message in metadata.raw.
            if (err.TryGetProperty("metadata", out var meta) && meta.ValueKind == JsonValueKind.Object
                && meta.TryGetProperty("raw", out var raw) && raw.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(raw.GetString()))
                message = $"{message} ({raw.GetString()})";
            return string.IsNullOrEmpty(code)
                ? $"Provider returned error: {message ?? "unknown error"}"
                : $"Provider returned error {code}: {message ?? "unknown error"}";
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Returns true when the base URL points to OpenAI's official API (not OpenRouter, etc.).</summary>
    private static bool IsDirectOpenAi(string baseUrl) =>
        baseUrl.Contains("api.openai.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Resolves the per-request <see cref="NativeWebSearchPlan"/> and
    /// <see cref="OpenAiDialect"/> using the centralised injector. Returns
    /// <c>(null, Other)</c> when the required dependencies are absent so
    /// the legacy code path remains intact.
    /// </summary>
    private (NativeWebSearchPlan? Plan, OpenAiDialect Dialect) ResolvePlanAndDialect(MessagesRequest req)
    {
        if (_webSearch is null) return (null, OpenAiDialect.Other);

        var effectiveBase = (_auth is IBaseUrlOverride { BaseUrl: { } ov } ? ov : _http.BaseAddress)?.ToString() ?? string.Empty;
        var dialect = OpenAiDialectResolver.Resolve(effectiveBase);
        var plan = NativeWebSearchInjector.Plan(req.Model, _webSearch, _capabilities, _hasBraveKey, _hasFirecrawlKey, req.WebSearch);
        return (plan, dialect);
    }

    private static async Task<ApiError> ParseErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var status = (int)response.StatusCode;
        bool retryable = status is 429 or >= 500;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var errorEl))
            {
                var errorType = errorEl.TryGetProperty("type", out var t) ? t.GetString() : null;
                var message = errorEl.TryGetProperty("message", out var m) ? m.GetString() : null;
                return ApiError.Api(status, errorType, message, body, retryable);
            }
        }
        catch (JsonException) { /* fall through */ }
        return ApiError.Api(status, null, null, body, retryable);
    }
}
