using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Api.Auth;
using Sovrant.Api.Providers;
using Sovrant.Api.Types;

namespace Sovrant.Api.Tests;

/// <summary>Replies as real servers stream them, including the ones that stray from the format or fail part-way.</summary>
public sealed class StreamedReplyTests
{
    private static readonly MessagesRequest s_request = new("m", 100, [InputMessage.UserText("hi")]);

    [Fact]
    public async Task Calls_That_All_Use_Index_0_Stay_Separate()
    {
        var events = await Read(OpenAi,
            Data("""{"id":"x","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"a","function":{"name":"Read","arguments":"{\"n\":1}"}}]}}]}"""),
            Data("""{"id":"x","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"b","function":{"name":"Read","arguments":"{\"n\":2}"}}]},"finish_reason":"tool_calls"}]}"""));

        Assert.Equal([(1, "a"), (2, "b")], Calls(events));
        Assert.Equal([(1, """{"n":1}"""), (2, """{"n":2}""")], Inputs(events));
    }

    [Fact]
    public async Task A_Call_Whose_Id_Is_Repeated_In_Every_Part_Stays_One_Call()
    {
        var events = await Read(OpenAi,
            Data("""{"id":"x","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"a","function":{"name":"Read","arguments":"{\"n\""}}]}}]}"""),
            Data("""{"id":"x","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"id":"a","function":{"name":"Read","arguments":":1}"}}]},"finish_reason":"tool_calls"}]}"""));

        Assert.Equal([(1, "a")], Calls(events));
    }

    [Theory]
    [InlineData("""{"id":"x","choices":[{"index":0,"delta":null,"finish_reason":"length"}]}""", "max_tokens")]
    [InlineData("""{"id":"x","choices":[]}""", null)] // a server that never gives a finish reason
    public async Task The_End_Of_A_Reply_And_Its_Tokens_Are_Always_Reported(string last, string? stopReason)
    {
        var events = await Read(OpenAi,
            Data("""{"id":"x","choices":[{"index":0,"delta":{"content":"hello"}}]}"""),
            Data(last),
            Data("""{"id":"x","choices":[],"usage":{"prompt_tokens":7,"completion_tokens":3}}"""));

        var end = Assert.Single(events.OfType<StreamEvent.MessageDelta>());
        Assert.Equal(stopReason, end.Delta.StopReason);
        Assert.Equal((7, 3), (end.Usage.InputTokens, end.Usage.OutputTokens));
    }

    [Fact]
    public async Task The_Messages_Api_Reports_The_Providers_Own_Error()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Read(MessagesApi, HttpStatusCode.BadRequest,
            """{"type":"error","error":{"type":"invalid_request_error","message":"credit balance is too low"}}"""));

        Assert.Equal("API error 400 (invalid_request_error): credit balance is too low", ex.Message);
    }

    [Fact]
    public async Task The_Messages_Api_Failing_Part_Way_Is_An_Error()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Read(MessagesApi,
            "event: error\ndata: {\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}\n\n"));

        Assert.Equal("Provider returned error: Overloaded", ex.Message);
    }

    [Theory]
    [InlineData("error", """{"type":"error","code":"server_error","message":"it broke"}""")]
    [InlineData("response.failed", """{"response":{"status":"failed","error":{"code":"server_error","message":"it broke"}}}""")]
    public async Task The_Responses_Api_Failing_Part_Way_Is_An_Error(string type, string data)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Read(ResponsesApi, $"event: {type}\ndata: {data}\n\n"));

        Assert.Equal("Provider returned error: it broke", ex.Message);
    }

    [Fact]
    public async Task The_Responses_Api_Stopping_At_The_Limit_Is_Reported()
    {
        var events = await Read(ResponsesApi,
            "event: response.output_text.delta\ndata: {\"delta\":\"half\"}\n\n",
            "event: response.incomplete\ndata: {\"response\":{\"usage\":{\"input_tokens\":7,\"output_tokens\":3}}}\n\n");

        Assert.Equal("max_tokens", Assert.Single(events.OfType<StreamEvent.MessageDelta>()).Delta.StopReason);
    }

    [Fact]
    public async Task A_Reply_Whose_Connection_Drops_Is_Not_A_Finished_Reply()
    {
        await Assert.ThrowsAsync<IOException>(() => Read(OpenAi, Data("""{"id":"x","choices":[{"index":0,"delta":{"content":"half"}}]}""")));
        await Assert.ThrowsAsync<IOException>(() => Read(ResponsesApi, "event: response.output_text.delta\ndata: {\"delta\":\"half\"}\n\n"));
        await Assert.ThrowsAsync<IOException>(() => Read(MessagesApi,
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"half\"}}\n\n"));

        // Some servers end with only [DONE].
        await Read(OpenAi, Data("""{"id":"x","choices":[{"index":0,"delta":{"content":"all"}}]}"""), "data: [DONE]\n\n");
    }

    private static ILlmProvider OpenAi(HttpClient http) => new OpenAiCompatProvider(http, new ApiKeyAuthProvider("k"), NullLogger.Instance);
    private static ILlmProvider MessagesApi(HttpClient http) => new ProviderApiProvider(http, new ApiKeyAuthProvider("k"), NullLogger<ProviderApiProvider>.Instance);
    private static ILlmProvider ResponsesApi(HttpClient http) => new OpenAiResponsesProvider(http, new ApiKeyAuthProvider("k"), NullLogger<OpenAiResponsesProvider>.Instance);

    private static string Data(string json) => $"data: {json}\n\n";

    private static List<(int Index, string Id)> Calls(IEnumerable<StreamEvent> events) =>
        events.OfType<StreamEvent.ContentBlockStart>().Where(e => e.ContentBlock is OutputContentBlock.ToolUseBlock)
            .Select(e => (e.Index, ((OutputContentBlock.ToolUseBlock)e.ContentBlock).Id)).ToList();

    private static List<(int Index, string Json)> Inputs(IEnumerable<StreamEvent> events) =>
        events.OfType<StreamEvent.ContentBlockDelta>().Where(e => e.Delta is ContentBlockDelta.InputJsonDelta)
            .Select(e => (e.Index, ((ContentBlockDelta.InputJsonDelta)e.Delta).PartialJson)).ToList();

    private static Task<List<StreamEvent>> Read(Func<HttpClient, ILlmProvider> create, params string[] body) =>
        Read(create, HttpStatusCode.OK, string.Concat(body));

    private static async Task<List<StreamEvent>> Read(Func<HttpClient, ILlmProvider> create, HttpStatusCode status, string body)
    {
        using var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/event-stream"),
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test/v1/") };
        var events = new List<StreamEvent>();
        await foreach (var ev in create(http).StreamAsync(s_request))
            events.Add(ev);
        return events;
    }
}
