using Sovrant.Runtime.Permissions;

namespace Sovrant.Cli;

/// <summary>Chooses the permission policy for the command line.</summary>
internal static class CliPermissions
{
    /// <summary>Why <c>--permission-mode</c> can't be this, or null when it can.</summary>
    internal static string? ModeError(string? value) =>
        value is null || (Enum.TryParse<PermissionMode>(value, ignoreCase: true, out var mode) && Enum.IsDefined(mode) && !char.IsDigit(value[0]))
            ? null
            : $"Unknown permission mode '{value}'. Use default, acceptEdits, bypassPermissions, dontAsk or plan.";

    /// <summary>
    /// The policy <c>--ci</c> puts in place of the usual one, or null to keep the usual one.
    /// Plan mode stays read-only in CI too.
    /// </summary>
    internal static IPermissionPolicy? ForCi(PermissionMode mode) =>
        mode == PermissionMode.Plan ? null : new CiPermissionPolicy();
}
