using System.Text.Json.Nodes;
using Sovrant.Api.OpenAi;
using Sovrant.Api.Providers;

namespace Sovrant.Api.Tests;

public sealed class PromptCachingTests
{
    private const string WithTools =
        """{"model":"m","messages":[{"role":"system","content":"rules"},{"role":"user","content":"hi"}],"tools":[{"type":"function"}]}""";

    [Fact]
    public void Claude_On_OpenRouter_Is_Marked_On_The_Request_And_The_System_Text()
    {
        var root = JsonNode.Parse(PromptCacheMarker.ForOpenRouter(WithTools, "anthropic/claude-sonnet"))!;

        Assert.Equal("ephemeral", (string?)root["cache_control"]!["type"]);
        var block = root["messages"]![0]!["content"]![0]!;
        Assert.Equal("rules", (string?)block["text"]);
        Assert.Equal("ephemeral", (string?)block["cache_control"]!["type"]);
        Assert.Equal("hi", (string?)root["messages"]![1]!["content"]);
    }

    [Fact]
    public void Qwen_On_OpenRouter_Is_Marked_On_The_System_Text_Only()
    {
        var root = JsonNode.Parse(PromptCacheMarker.ForOpenRouter(WithTools, "qwen/qwen3-max"))!;

        Assert.Null(root["cache_control"]);
        Assert.NotNull(root["messages"]![0]!["content"]![0]!["cache_control"]);
    }

    [Theory]
    [InlineData("openai/gpt-5")]
    [InlineData("deepseek/deepseek-v3.2")]
    [InlineData("qwen/qwen3.5-plus-02-15")]
    public void Other_Models_Are_Sent_As_They_Are(string model) =>
        Assert.Equal(WithTools, PromptCacheMarker.ForOpenRouter(WithTools, model));

    [Fact]
    public void A_Request_Without_Tools_Is_Not_Marked()
    {
        const string plain = """{"model":"m","system":"rules","messages":[]}""";

        Assert.Equal(plain, PromptCacheMarker.ForOpenRouter(plain, "anthropic/claude-sonnet"));
        Assert.Equal(plain, PromptCacheMarker.ForAnthropic(plain));
    }

    [Fact]
    public void Anthropic_Is_Marked_On_The_Request_And_The_System_Text()
    {
        const string request = """{"model":"m","system":"rules","messages":[],"tools":[{"name":"Read"}]}""";

        var root = JsonNode.Parse(PromptCacheMarker.ForAnthropic(request))!;

        Assert.NotNull(root["cache_control"]);
        Assert.NotNull(root["system"]![0]!["cache_control"]);
    }

    [Fact]
    public void Cached_Tokens_Are_Counted_Apart_From_New_Input()
    {
        var usage = FormatConverter.ToUsage(new OpenAiUsage(1000, 50, 1050)
        {
            PromptTokensDetails = new OpenAiPromptTokensDetails(CachedTokens: 700, CacheWriteTokens: 100),
        });

        Assert.Equal((200, 700, 100, 50),
            (usage.InputTokens, usage.CacheReadInputTokens, usage.CacheCreationInputTokens, usage.OutputTokens));
        Assert.Equal(1000, usage.PromptTokens);
    }
}
