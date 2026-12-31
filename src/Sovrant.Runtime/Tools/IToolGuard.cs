using System.Text.Json;
using Sovrant.Runtime.Folders;

namespace Sovrant.Runtime.Tools;

/// <summary>What the rules say about a tool call.</summary>
/// <param name="Block">The error to return instead of running the tool, or null.</param>
/// <param name="MustAsk">Whether a rule wants a person to approve this very call.</param>
/// <param name="Scope">What the tool may search; begin it around the call. Null for no limit.</param>
public sealed record ToolGuardResult(ToolExecutionResult? Block, bool MustAsk, FolderScope? Scope = null);

/// <summary>
/// The rules that hold even when a caller skips approval prompts: host policy, command rules and folder
/// limits. A caller that runs a tool without <see cref="IToolExecutor.ExecuteAsync"/> asks this first.
/// </summary>
public interface IToolGuard
{
    /// <summary>Checks a call without running it or asking anyone.</summary>
    Task<ToolGuardResult> CheckAsync(string toolName, JsonElement input, CancellationToken ct = default);
}
