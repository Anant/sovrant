using System.Text.Json.Serialization;

namespace Sovrant.Api.Types;

/// <summary>Token usage information from the API.</summary>
public sealed record Usage(
    [property: JsonPropertyName("input_tokens")] int InputTokens,
    [property: JsonPropertyName("cache_creation_input_tokens")] int CacheCreationInputTokens = 0,
    [property: JsonPropertyName("cache_read_input_tokens")] int CacheReadInputTokens = 0,
    [property: JsonPropertyName("output_tokens")] int OutputTokens = 0)
{
    /// <summary>Gets the total number of tokens used.</summary>
    public int TotalTokens => PromptTokens + OutputTokens;

    /// <summary>Everything sent: tokens billed as new, written to the cache and read from it.</summary>
    [JsonIgnore]
    public int PromptTokens => InputTokens + CacheCreationInputTokens + CacheReadInputTokens;

    /// <summary>Splits a prompt count that includes the cached tokens, as OpenAI-style APIs report it.</summary>
    public static Usage FromPrompt(int promptTokens, int cacheRead, int cacheWrite, int outputTokens) =>
        new(Math.Max(0, promptTokens - cacheRead - cacheWrite), cacheWrite, cacheRead, outputTokens);
}
