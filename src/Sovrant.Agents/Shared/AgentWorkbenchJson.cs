using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sovrant.Agents.Shared;

/// <summary>How agent definitions and runs are written on a Sovrant Server's API.</summary>
public static class AgentWorkbenchJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };
}
