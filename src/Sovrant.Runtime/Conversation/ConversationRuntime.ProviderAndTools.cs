using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sovrant.Api.Routing;
using Sovrant.Api.Types;
using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Hooks;
using Sovrant.Runtime.Memory;
using Sovrant.Runtime.Session;
using Sovrant.Api.Capabilities;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Tools;
using Sovrant.Runtime.Workspaces;

namespace Sovrant.Runtime.Conversation;

// Provider names and errors, and which tools a turn offers.
public sealed partial class ConversationRuntime
{
    /// <summary>
    /// Simple heuristic to detect if the user's message likely requires tool use.
    /// Short greetings, questions, and conversational messages return false.
    /// Messages that mention files, code, commands, etc. return true.
    /// </summary>
    /// <summary>
    /// Caps max_tokens to a value the model is known to support.
    /// Older gpt-4 variants (gpt-4, gpt-4-turbo, gpt-3.5) only support 4096 output tokens.
    /// Modern models (gpt-4o, gpt-4.1, gpt-4.5, gpt-5) support 16K+.
    /// </summary>
    private static int CapMaxTokens(string model, int configured)
    {
        var name = model;
        var slash = model.LastIndexOf('/', StringComparison.Ordinal);
        if (slash >= 0) name = model[(slash + 1)..];

        // gpt-4o / gpt-4o-mini — max output 16384
        if (name.StartsWith("gpt-4o", StringComparison.OrdinalIgnoreCase))
            return Math.Min(configured, 16_384);

        // gpt-4.1, gpt-4.1-mini, gpt-4.1-nano — max output 32768
        if (name.StartsWith("gpt-4.1", StringComparison.OrdinalIgnoreCase))
            return Math.Min(configured, 32_768);

        // gpt-4.5 — max output 16384
        if (name.StartsWith("gpt-4.5", StringComparison.OrdinalIgnoreCase))
            return Math.Min(configured, 16_384);

        // gpt-5 — pass through (high output limit)
        if (name.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase))
            return configured;

        // o-series reasoning models — max output varies but 100K is safe
        if (name.StartsWith("o1", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("o3", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("o4", StringComparison.OrdinalIgnoreCase))
            return Math.Min(configured, 100_000);

        // Legacy gpt-4 and gpt-3.5 — cap at 4096
        if (name.StartsWith("gpt-4", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("gpt-3", StringComparison.OrdinalIgnoreCase))
            return Math.Min(configured, 4096);

        // Non-OpenAI models (DeepSeek, Claude, Llama, etc.) — pass through
        return configured;
    }

    /// <summary>
    /// Derives a human-friendly provider name from the provider's base URL host.
    /// E.g. "openrouter.ai" → "OpenRouter", "api.openai.com" → "OpenAI".
    /// Falls back to the provider's internal name if the host isn't recognized.
    /// </summary>
    private static string FriendlyProviderName(Sovrant.Api.Providers.ILlmProvider provider)
    {
        var host = provider.BaseUrl.Host;
        // Local endpoints are reached through the primary provider at the profile's URL (Phase 138);
        // Ollama's and LM Studio's standard ports identify them.
        if (provider.BaseUrl.IsLoopback && provider.BaseUrl.Port == 11434) return "Ollama";
        if (provider.BaseUrl.IsLoopback && provider.BaseUrl.Port == 1234) return "LM Studio";
        if (host.Contains("openrouter", StringComparison.OrdinalIgnoreCase)) return "OpenRouter";
        if (host.Contains("openai", StringComparison.OrdinalIgnoreCase)) return "OpenAI";
        if (host.Contains("anthropic", StringComparison.OrdinalIgnoreCase)) return "Anthropic";
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1") return "Local";
        if (host.Contains("ollama", StringComparison.OrdinalIgnoreCase)) return "Ollama";
        if (host.Contains("groq", StringComparison.OrdinalIgnoreCase)) return "Groq";
        if (host.Contains("together", StringComparison.OrdinalIgnoreCase)) return "Together";
        if (host.Contains("mistral", StringComparison.OrdinalIgnoreCase)) return "Mistral";
        if (host.Contains("deepseek", StringComparison.OrdinalIgnoreCase)) return "DeepSeek";
        if (host.Contains("google", StringComparison.OrdinalIgnoreCase)) return "Google";
        // Fallback: capitalize the first segment of the host.
        var firstSegment = host.Split('.')[0];
        return char.ToUpperInvariant(firstSegment[0]) + firstSegment[1..];
    }

    /// <summary>
    /// Enriches a raw provider error with model and provider context so the UI
    /// can show the user exactly which model/provider failed and why.
    /// </summary>
    private static string FormatProviderError(string rawError, string providerName, string model)
    {
        // Strip provider prefix from model for display (e.g. "google/gemma-4:free" → "gemma-4:free")
        var displayModel = model;
        var slash = model.LastIndexOf('/', StringComparison.Ordinal);
        if (slash >= 0) displayModel = model[(slash + 1)..];

        return $"[{providerName} · {displayModel}] {rawError}";
    }

    private static readonly string[] s_shortToolKeywords =
    [
        "read", "write", "run", "list", "find", "search",
        "edit", "create", "delete", "fix", "debug",
    ];

    private static readonly string[] s_longToolKeywords =
    [
        "file", "directory", "folder", "code", "function", "class", "method",
        "read", "write", "edit", "create", "delete", "remove", "rename",
        "run", "execute", "command", "shell", "bash", "powershell",
        "search", "find", "grep", "glob", "list",
        "fix", "debug", "refactor", "test", "build", "compile",
        "install", "deploy", "commit", "push", "pull",
        "api", "endpoint", "database", "migration",
        "implement", "add", "update", "modify", "change",
        "research", "look up", "fetch", "download", "web", "url", "http",
        "explain", "analyze", "review", "check", "show", "open",
    ];

    private static bool LooksLikeToolRequest(string message)
    {
        ArgumentNullException.ThrowIfNull(message);

        // OrdinalIgnoreCase avoids the ToLowerInvariant() string allocation
        // per call — Contains with that comparer does case folding inline.
        var keywords = message.Length < 20 ? s_shortToolKeywords : s_longToolKeywords;
        foreach (var kw in keywords)
        {
            if (message.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // Check for file paths (contains / or \ with an extension).
        if (message.Contains('/', StringComparison.Ordinal) || message.Contains('\\', StringComparison.Ordinal))
            return true;

        return false;
    }

    /// <summary>
    /// Returns true when at least one MCP server is active for the current session.
    /// Null allow-list = all connected servers active. Empty list = all disabled.
    /// </summary>
    private bool HasActiveMcpServers()
    {
        if (_mcpClients is null || !_mcpClients.HasClients)
            return false;
        var allowed = SessionContext.Current?.AllowedMcpServers;
        // Empty list means user explicitly disabled all MCP for this session.
        return allowed is not { Count: 0 };
    }

    /// <summary>
    /// Returns a system-prompt suffix listing the MCP servers active for this
    /// session, or null when none are active. Appended per-turn so the model
    /// always knows which external tools are available.
    /// </summary>
    private string? BuildMcpHint()
    {
        if (_mcpClients is null || !_mcpClients.HasClients)
            return null;
        var allowed = SessionContext.Current?.AllowedMcpServers;
        if (allowed is { Count: 0 })
            return null;

        var activeServers = allowed is { Count: > 0 }
            ? (IEnumerable<string>)allowed
            : _mcpClients.Clients.Keys;

        var list = string.Join(", ", activeServers);
        return $"\n\nThe following MCP server(s) are enabled for this session: {list}. " +
               "Their tools are already available in your tool list — call them directly " +
               "to fulfil any request related to those services.";
    }

    /// <summary>
    /// Safety-net cap applied when no per-model <c>MaxTools</c> override is
    /// configured — matches the OpenAI Chat Completions API's documented hard
    /// limit of 128 tool definitions per request, shared by every
    /// OpenAI-compatible provider Sovrant routes through.
    /// </summary>
    private const int DefaultMaxToolsFallback = 128;

    /// <summary>
    /// Filters the tool list based on model capabilities and the per-session
    /// MCP connection allow-list. If the model doesn't support native tools,
    /// returns empty. If <see cref="SessionConfig.AllowedMcpServers"/> is set,
    /// MCP-sourced tools whose server isn't on the list are dropped.
    /// </summary>
    private IReadOnlyList<ToolDefinition> FilterToolsForModel(
        IReadOnlyList<ToolDefinition> tools,
        IReadOnlySet<string>? mcpToolFilter = null)
    {
        if (tools.Count == 0)
            return tools;

        // Per-session MCP gating — drop tools registered from servers the user
        // didn't select for this session. Non-MCP tools are unaffected.
        // The HashSet is cached on SessionConfig so we don't rebuild it per turn.
        var allowSet = SessionContext.Current?.AllowedMcpServersSet;
        if (allowSet is not null && _mcpClients is not null)
        {
            tools = tools
                .Where(t => !_mcpClients.ToolToServer.TryGetValue(t.Name, out var server)
                            || allowSet.Contains(server))
                .ToList();
        }

        // Phase 116 G — per-turn MCP tool relevance filter. When the knowledge router
        // scored MCP tools and produced a non-null filter, drop MCP tools not in the set.
        // Non-MCP tools (not in ToolToServer) are always passed through unchanged.
        if (mcpToolFilter is not null && _mcpClients is not null)
        {
            tools = tools
                .Where(t => !_mcpClients.ToolToServer.ContainsKey(t.Name)
                            || mcpToolFilter.Contains(t.Name))
                .ToList();
        }

        tools = ApplyToolGroups(tools);

        if (_capabilityRegistry is null)
            return tools.Count > DefaultMaxToolsFallback
                ? tools.Take(DefaultMaxToolsFallback).ToList()
                : tools;

        var caps = _capabilityRegistry.GetCapabilities(Model);

        // Model doesn't support native tool calling — don't send tools.
        if (!caps.NativeTools)
            return [];

        // Per-model MaxTools overrides (for models that degrade with many tools)
        // take priority, but nothing populates MaxTools for the vast majority of
        // models today. Falling back to "no limit" there is unsafe: OpenAI's Chat
        // Completions API — and every OpenAI-compatible provider behind it
        // (OpenRouter, Ollama, etc.) — hard-rejects requests with more than 128
        // tool definitions with a 400. Fall back to that ceiling instead of
        // sending the registry unbounded.
        var max = caps.MaxTools is > 0 ? Math.Min(caps.MaxTools.Value, DefaultMaxToolsFallback) : DefaultMaxToolsFallback;
        if (tools.Count > max)
            return tools.Take(max).ToList();

        return tools;
    }
}
