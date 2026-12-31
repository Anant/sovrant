using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sovrant.Api.Auth;
using Sovrant.Api.Routing;
using Sovrant.Client.Remote;
using Sovrant.Runtime.Logging;
using Sovrant.Cli;
using Sovrant.Commands;
using Sovrant.Runtime;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Storage;
using Sovrant.Agents;
using Sovrant.Tools;
using Sovrant.Tools.Extended;
using Sovrant.Mcp;
using Microsoft.Extensions.Hosting;
using Spectre.Console;
using System.CommandLine;
using System.Text.Json;

// ── CI output types ──────────────────────────────────────────────────────────

sealed record CiOutput(
    bool success,
    string text,
    List<CiToolCallResult> tool_calls,
    List<string> errors,
    int input_tokens,
    int output_tokens,
    decimal? estimated_usd = null,
    string? cost_source = null,
    string? clarification = null,
    CiPlanInfo? plan = null,
    List<CiStepProgress>? step_progress = null);

sealed record CiToolCallResult(
    string id,
    string tool_name,
    string? content,
    bool is_error);

sealed record CiPlanInfo(
    string plan_id,
    string formatted_plan,
    bool requires_approval);

sealed record CiStepProgress(
    int current,
    int total,
    string intent,
    string status);

static class CiJsonOptions
{
    internal static readonly JsonSerializerOptions Instance = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };
}

// Logical name → credential-store key mapping for the `sovrant auth` subcommand group.
// Keys live exclusively in the encrypted credential store — no env var aliases.
static class AuthCommandRegistry
{
    public static readonly (string Name, string Key)[] Names =
    [
        ("llm",        Sovrant.Api.Auth.CredentialKeys.LlmApiKey),
        ("provider",   Sovrant.Api.Auth.CredentialKeys.ProviderApiKey),
        ("brave",      Sovrant.Api.Auth.CredentialKeys.BraveApiKey),
        ("firecrawl",  Sovrant.Api.Auth.CredentialKeys.FirecrawlApiKey),
        ("openrouter", Sovrant.Api.Auth.CredentialKeys.OpenRouterApiKey),
    ];

    public static string? ResolveKey(string name)
    {
        foreach (var (n, k) in Names)
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                return k;
        return null;
    }
}
