using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Sovrant.Api;
using Sovrant.Api.Providers;
using Sovrant.Api.Routing;
using Sovrant.Api.Types;

namespace Sovrant.Agents.Tests;

/// <summary>A model that answers each request with whatever <paramref name="answer"/> makes of it.</summary>
internal sealed class ScriptedModel(Func<MessagesRequest, CancellationToken, Task<ScriptedModel.Answer>> answer) : ILlmProvider, ISmartRouter
{
    /// <summary>Text, or a call to <paramref name="Tool"/>.</summary>
    internal sealed record Answer(string? Text = null, string? Tool = null, string Input = "{}");

    public ConcurrentQueue<MessagesRequest> Requests { get; } = [];
    public string Name => "fake";
    public Uri BaseUrl => new("http://localhost");
    public bool IntentRoutingEnabled { get; set; }

    /// <summary>The person's or task's text in a request.</summary>
    public static string PromptOf(MessagesRequest r) =>
        string.Concat(r.Messages[0].Content.OfType<InputContentBlock.TextBlock>().Select(t => t.Text));

    public async IAsyncEnumerable<StreamEvent> StreamAsync(MessagesRequest req, [EnumeratorCancellation] CancellationToken ct = default)
    {
        Requests.Enqueue(req);
        var reply = await answer(req, ct);
        if (reply.Text is { } text)
        {
            yield return new StreamEvent.ContentBlockStart(0, new OutputContentBlock.TextBlock(""));
            yield return new StreamEvent.ContentBlockDelta(0, new ContentBlockDelta.TextDelta(text));
        }
        if (reply.Tool is { } tool)
        {
            yield return new StreamEvent.ContentBlockStart(1, new OutputContentBlock.ToolUseBlock(Guid.NewGuid().ToString("N"), tool, default));
            yield return new StreamEvent.ContentBlockDelta(1, new ContentBlockDelta.InputJsonDelta(reply.Input));
        }
        yield return new StreamEvent.MessageDelta(new MessageDelta(reply.Tool is null ? "end_turn" : "tool_use", null), new Usage(InputTokens: 1000, OutputTokens: 50));
    }

    public Task<Result<MessageResponse>> SendAsync(MessagesRequest req, CancellationToken ct = default) => throw new NotSupportedException();
    public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task<ILlmProvider> RouteAsync(MessagesRequest req, CancellationToken ct = default) => Task.FromResult<ILlmProvider>(this);
    public Task RecordResultAsync(string providerName, bool success, double durationMs, CancellationToken ct = default) => Task.CompletedTask;
    public IReadOnlyList<ProviderStatus> GetStatus() => [];
    public Task PinProviderAsync(string? providerName, CancellationToken ct = default) => Task.CompletedTask;
    public Task<RoutingDecision> RouteWithIntentAsync(MessagesRequest req, CancellationToken ct = default) =>
        Task.FromResult(new RoutingDecision(this, null, null, null));
}
