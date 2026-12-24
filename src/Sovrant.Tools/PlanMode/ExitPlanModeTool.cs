using System.Text.Json;
using Sovrant.Api.Types;
using Sovrant.Runtime.Permissions;

namespace Sovrant.Tools.PlanMode;

/// <summary>
/// Exits Plan mode and returns to the mode in force before it.
/// </summary>
public sealed class ExitPlanModeTool : ITool
{
    private static readonly ToolDefinition s_definition = new("ExitPlanMode", CreateSchema())
    {
        Description =
            "Exits Plan mode and restores write access. " +
            "Returns to the previous permission mode, or to Default if asked.",
    };

    private readonly IPermissionModeAccessor _accessor;

    public ExitPlanModeTool(IPermissionModeAccessor accessor) => _accessor = accessor;

    public ToolDefinition Definition => s_definition;

    public Task<string> ExecuteAsync(JsonElement input, CancellationToken ct = default)
    {
        if (_accessor.Mode != PermissionMode.Plan)
            return Task.FromResult($"Not in Plan mode (current: {_accessor.Mode}). No change made.");

        // The model may ask for the stricter Default, but can never pick a more permissive mode
        // than the one the person had.
        var targetMode = input.GetStringProp("permission_mode") == "Default"
            ? PermissionMode.Default
            : PlanModeMemory.Recall(_accessor) ?? PermissionMode.Default;

        _accessor.Mode = targetMode;
        return Task.FromResult($"Exited Plan mode. Permission mode is now: {targetMode}.");
    }


    private static JsonElement CreateSchema() => JsonDocument.Parse("""
        {
            "type": "object",
            "properties": {
                "permission_mode": {
                    "type": "string",
                    "description": "Pass Default to return to asking before changes. Otherwise the previous mode is restored.",
                    "enum": ["Default"]
                }
            }
        }
        """).RootElement;
}
