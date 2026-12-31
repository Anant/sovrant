using Sovrant.Runtime.Permissions;

namespace Sovrant.Cli.Tests;

public sealed class CliPermissionsTests
{
    [Fact]
    public void Ci_leaves_plan_mode_in_charge() => Assert.Null(CliPermissions.ForCi(PermissionMode.Plan));

    [Theory]
    [InlineData(PermissionMode.Default)]
    [InlineData(PermissionMode.AcceptEdits)]
    [InlineData(PermissionMode.BypassPermissions)]
    [InlineData(PermissionMode.DontAsk)]
    public void Ci_uses_its_own_policy_in_other_modes(PermissionMode mode) =>
        Assert.IsType<CiPermissionPolicy>(CliPermissions.ForCi(mode));
}
