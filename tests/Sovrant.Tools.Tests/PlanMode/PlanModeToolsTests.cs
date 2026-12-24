using System.Text.Json;
using Sovrant.Runtime.Permissions;
using Sovrant.Tools.PlanMode;

namespace Sovrant.Tools.Tests.PlanMode;

public sealed class PlanModeToolsTests
{
    [Theory]
    [InlineData(PermissionMode.Default, "{}", PermissionMode.Default)]
    [InlineData(PermissionMode.Default, """{"permission_mode":"BypassPermissions"}""", PermissionMode.Default)]
    [InlineData(PermissionMode.AcceptEdits, """{"permission_mode":"DontAsk"}""", PermissionMode.AcceptEdits)]
    [InlineData(PermissionMode.AcceptEdits, """{"permission_mode":"Default"}""", PermissionMode.Default)]
    public async Task ExitPlanMode_NeverLoosensTheModeThePersonHad(PermissionMode before, string input, PermissionMode after)
    {
        var accessor = new MutableCliPermissionPolicy(before);
        await new EnterPlanModeTool(accessor).ExecuteAsync(JsonDocument.Parse("{}").RootElement);

        await new ExitPlanModeTool(accessor).ExecuteAsync(JsonDocument.Parse(input).RootElement);

        Assert.Equal(after, accessor.Mode);
    }
}
