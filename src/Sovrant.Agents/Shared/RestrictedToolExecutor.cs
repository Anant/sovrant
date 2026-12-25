using System.Text.Json;
using Sovrant.Runtime.Tools;

namespace Sovrant.Agents.Shared;

/// <summary>Holds an agent to the tools it was given: a call to any other tool is answered with an error.</summary>
internal sealed class RestrictedToolExecutor(IToolExecutor inner, IToolRegistry allowed) : IToolExecutor
{
    public Task<ToolExecutionResult> ExecuteAsync(string toolName, JsonElement input, CancellationToken ct = default) =>
        allowed.TryGetHandler(toolName, out _)
            ? inner.ExecuteAsync(toolName, input, ct)
            : Task.FromResult(new ToolExecutionResult(false, $"Tool '{toolName}' is not available to this agent.", IsError: true));
}
