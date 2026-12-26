using Sovrant.Runtime.Permissions;

namespace Sovrant.Cli;

/// <summary>Chooses the permission policy for the command line.</summary>
internal static class CliPermissions
{
    /// <summary>
    /// The policy <c>--ci</c> puts in place of the usual one, or null to keep the usual one.
    /// Plan mode stays read-only in CI too.
    /// </summary>
    internal static IPermissionPolicy? ForCi(PermissionMode mode) =>
        mode == PermissionMode.Plan ? null : new CiPermissionPolicy();
}
