using System.Text.Json;

namespace Sovrant.Runtime.Tools;

/// <summary>Executes tool invocations after permission checks.</summary>
public interface IToolExecutor
{
    /// <summary>Executes the named tool with the given JSON input.</summary>
    /// <param name="toolName">The tool to execute.</param>
    /// <param name="input">The tool's input parameters as a JSON element.</param>
    /// <param name="ct">A cancellation token.</param>
    /// <returns>The execution result, which may indicate success or failure.</returns>
    Task<ToolExecutionResult> ExecuteAsync(string toolName, JsonElement input, CancellationToken ct = default);
}

/// <summary>A tool call an integration's view asked for (Phase 102).</summary>
/// <param name="Server">The integration whose view is asking; only its own tools can be called.</param>
/// <param name="Handler">Calls the integration.</param>
/// <param name="Approve">Puts the request to the person. Always asked, after the checks that could refuse it.</param>
public sealed record ViewToolCall(
    string Server,
    string ToolName,
    JsonElement Input,
    Func<JsonElement, CancellationToken, Task<string>> Handler,
    Func<CancellationToken, Task<bool>> Approve);

/// <summary>Runs a view's tool call with the same checks as the model's.</summary>
public interface IViewToolExecutor
{
    Task<ToolExecutionResult> ExecuteForViewAsync(ViewToolCall call, CancellationToken ct = default);
}

/// <summary>The result of executing a tool.</summary>
/// <param name="Success">Whether the tool executed without error.</param>
/// <param name="Output">The tool's output text.</param>
/// <param name="IsError">Whether the output should be presented as an error to the model.</param>
public sealed record ToolExecutionResult(bool Success, string Output, bool IsError = false);
