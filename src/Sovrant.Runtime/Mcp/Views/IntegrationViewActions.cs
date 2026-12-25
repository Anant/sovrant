using System.Text.Json;
using ModelContextProtocol.Protocol;
using Sovrant.Runtime.Hooks;
using Sovrant.Runtime.Tools;

namespace Sovrant.Runtime.Mcp.Views;

/// <summary>How an app answers a view's request: it shows the approval card and runs it through <see cref="IntegrationViewActions"/>.</summary>
public delegate Task<string> ViewCallHandler(string server, string toolName, string argumentsJson, Func<CancellationToken, Task<bool>> approve);

/// <summary>
/// Phase 102 — what happens when a view asks to do something. The request is untrusted: it may only name a tool of the
/// view's own integration, goes through the hooks and checks any tool call does, and is always put to the person.
/// </summary>
public sealed class IntegrationViewActions(
    IntegrationViews views,
    McpClientRegistry clients,
    IViewToolExecutor executor,
    IHookRunner hooks)
{
    private const int MaxArguments = 16_000;

    /// <summary>
    /// Runs the request and returns what to answer the view with, as an MCP tool result. Call it inside the
    /// conversation's <see cref="Conversation.SessionContext"/>, so its permission mode and rules apply.
    /// </summary>
    public async Task<string> CallAsync(
        string server, string toolName, string argumentsJson, string sessionId,
        Func<CancellationToken, Task<bool>> approve, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(argumentsJson);
        if (!views.ViewMayCall(server, toolName))
            return Refusal($"The {server} integration has no tool '{toolName}' a view can use.");
        if (!clients.Clients.TryGetValue(server, out var client))
            return Refusal($"The {server} integration is not connected.");
        if (Parse(argumentsJson) is not { } input)
            return Refusal("The request's details could not be read.");

        var before = new HookContext(HookEvent.PreToolUse, sessionId, ToolName: toolName, ToolInput: input.ToString());
        if (!await hooks.RunAsync(HookEvent.PreToolUse, before, ct).ConfigureAwait(false))
            return Refusal("Blocked by PreToolUse hook.");

        CallToolResult? answer = null;
        var call = new ViewToolCall(server, toolName, input, async (arguments, token) =>
        {
            answer = await client.CallToolAsync(toolName,
                arguments.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone(), StringComparer.Ordinal),
                cancellationToken: token).ConfigureAwait(false);
            return string.Join('\n', answer.Content.OfType<TextContentBlock>().Select(c => c.Text));
        }, approve);
        var result = await executor.ExecuteForViewAsync(call, ct).ConfigureAwait(false);

        var failed = result.IsError || answer?.IsError == true;
        var after = failed ? HookEvent.PostToolUseFailure : HookEvent.PostToolUse;
        await hooks.RunAsync(after, new HookContext(after, sessionId, ToolName: toolName, ToolOutput: result.Output, IsError: failed), ct)
            .ConfigureAwait(false);

        return result.IsError || answer is null
            ? Refusal(result.Output)
            : JsonSerializer.Serialize(answer, ModelContextProtocol.McpJsonUtilities.DefaultOptions);
    }

    /// <summary>An answer that says why nothing happened.</summary>
    public static string Refusal(string why) => JsonSerializer.Serialize(
        new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = why }] },
        ModelContextProtocol.McpJsonUtilities.DefaultOptions);

    private static JsonElement? Parse(string json)
    {
        if (json.Length > MaxArguments) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
