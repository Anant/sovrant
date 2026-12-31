using System.Text.Json.Nodes;
using Sovrant.Api.OpenAi;

namespace Sovrant.Api.Providers;

/// <summary>
/// Asks providers that only cache when told to (Claude, Qwen) to cache the part of a request that repeats. OpenAI,
/// DeepSeek, Grok and recent Gemini cache by themselves and get nothing added.
/// </summary>
/// <remarks>
/// Only requests that carry tools are marked. Those repeat on every tool round; a one-off request would pay for writing
/// a cache that nothing reads.
/// </remarks>
internal static class PromptCacheMarker
{
    // The Qwen models OpenRouter lists as taking explicit markers.
    private static readonly HashSet<string> s_qwen = new(StringComparer.OrdinalIgnoreCase)
    {
        "qwen/qwen3-max", "qwen/qwen-plus", "qwen/qwen3.6-plus", "qwen/qwen3-coder-plus", "qwen/qwen3-coder-flash",
    };

    /// <summary>A chat completions request on its way to OpenRouter.</summary>
    public static string ForOpenRouter(string json, string model)
    {
        var claude = model.StartsWith("anthropic/", StringComparison.OrdinalIgnoreCase);
        if (!claude && !s_qwen.Contains(model)) return json;
        if (JsonNode.Parse(json) is not JsonObject root || !HasTools(root)) return json;

        // Claude: the top-level marker follows the end of the conversation, for the tool rounds of one message.
        if (claude) root["cache_control"] = Ephemeral();

        // The marker on the system text covers the tools and instructions, which the next message shares too.
        if (root["messages"] is JsonArray { Count: > 0 } messages
            && messages[0] is JsonObject first
            && (string?)first["role"] == "system"
            && first["content"] is JsonValue content)
        {
            first["content"] = TextBlocks(content.GetValue<string>());
        }
        return root.ToJsonString();
    }

    /// <summary>A request to Anthropic's own messages API.</summary>
    public static string ForAnthropic(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject root || !HasTools(root)) return json;
        root["cache_control"] = Ephemeral();
        if (root["system"] is JsonValue system)
            root["system"] = TextBlocks(system.GetValue<string>());
        return root.ToJsonString();
    }

    private static bool HasTools(JsonObject root) => root["tools"] is JsonArray { Count: > 0 };

    private static JsonObject Ephemeral() => new() { ["type"] = "ephemeral" };

    private static JsonArray TextBlocks(string text) =>
        new(new JsonObject { ["type"] = "text", ["text"] = text, ["cache_control"] = Ephemeral() });
}
