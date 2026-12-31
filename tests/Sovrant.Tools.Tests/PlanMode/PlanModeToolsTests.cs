using System.Text.Json;
using Sovrant.Runtime.Conversation;
using Sovrant.Runtime.Permissions;
using Sovrant.Tools.PlanMode;

namespace Sovrant.Tools.Tests.PlanMode;

public sealed class PlanModeToolsTests
{
    private const string Plan = """{"steps":["Read the code","Fix it"]}""";

    [Theory]
    [InlineData(PermissionMode.Default, null, PermissionMode.Default)]
    [InlineData(PermissionMode.Default, "BypassPermissions", PermissionMode.Default)]
    [InlineData(PermissionMode.AcceptEdits, "DontAsk", PermissionMode.AcceptEdits)]
    [InlineData(PermissionMode.AcceptEdits, "Default", PermissionMode.Default)]
    [InlineData(PermissionMode.BypassPermissions, null, PermissionMode.BypassPermissions)]
    public async Task ExitPlanMode_NeverLoosensTheModeThePersonHad(PermissionMode before, string? asked, PermissionMode after)
    {
        var accessor = new MutableCliPermissionPolicy(before);
        await new EnterPlanModeTool(accessor).ExecuteAsync(Json("{}"));

        await Exit(accessor, new Person(steps => new(true, steps)), JsonSerializer.Serialize(new { steps = new[] { "Fix it" }, permission_mode = asked }));

        Assert.Equal(after, accessor.Mode);
    }

    [Fact]
    public async Task ARefusedPlan_KeepsPlanModeOn()
    {
        var accessor = new MutableCliPermissionPolicy(PermissionMode.Plan);
        var person = new Person(_ => PlanAnswer.Declined);

        var result = await Exit(accessor, person, Plan);

        Assert.Equal(["Read the code", "Fix it"], person.Asked!);
        Assert.Equal(PermissionMode.Plan, accessor.Mode);
        Assert.Null(PlanSteps.After("ExitPlanMode", Json(Plan), result));
    }

    [Theory]
    [InlineData(PermissionMode.Default, PermissionMode.Plan)]
    [InlineData(PermissionMode.DontAsk, PermissionMode.DontAsk)]
    public async Task WithNobodyToAsk_APlanRunsOnlyWherePromptsAreOff(PermissionMode before, PermissionMode after)
    {
        var accessor = new MutableCliPermissionPolicy(before);
        await new EnterPlanModeTool(accessor).ExecuteAsync(Json("{}"));

        await Exit(accessor, new DenyAllConfirmationHandler(), Plan);

        Assert.Equal(after, accessor.Mode);
    }

    [Theory]
    [InlineData(PermissionMode.DontAsk, true)] // The Server's default. A connected app has a person to ask.
    [InlineData(PermissionMode.BypassPermissions, false)]
    public async Task AModeWithoutPrompts_StillShowsThePlanUnlessItBypassesEverything(PermissionMode mode, bool asks)
    {
        var person = new Person(_ => PlanAnswer.Declined);

        var result = await Exit(new MutableCliPermissionPolicy(mode), person, Plan);

        Assert.Equal(asks, person.Asked is not null);
        Assert.Equal(asks, PlanSteps.After("ExitPlanMode", Json(Plan), result) is null);
    }

    [Fact]
    public async Task TheStepsAsThePersonLeftThem_AreTheOnesToDo()
    {
        var result = await Exit(new MutableCliPermissionPolicy(PermissionMode.Plan), new Person(_ => new(true, ["Read the code", "  Fix it,\nthen test  ", ""])), Plan);

        Assert.Contains("after changing the steps", result, StringComparison.Ordinal);
        Assert.Equal([new PlanStep("Read the code"), new PlanStep("Fix it, then test")], PlanSteps.After("ExitPlanMode", Json(Plan), result)!);
    }

    [Fact]
    public async Task APlanApprovedWithNoStepsLeft_IsNotRun()
    {
        var accessor = new MutableCliPermissionPolicy(PermissionMode.Plan);

        await Exit(accessor, new Person(_ => new(true, [" "])), Plan);

        Assert.Equal(PermissionMode.Plan, accessor.Mode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"steps":"all of it"}""")]
    [InlineData("""{"steps":[" ",3]}""")]
    public async Task PlanMode_IsNotLeftWithoutSteps(string input)
    {
        var accessor = new MutableCliPermissionPolicy(PermissionMode.Plan);
        var person = new Person(steps => new(true, steps));

        Assert.StartsWith("Error:", await Exit(accessor, person, input), StringComparison.Ordinal);

        Assert.Null(person.Asked);
        Assert.Equal(PermissionMode.Plan, accessor.Mode);
    }

    [Fact]
    public async Task APlanOutsidePlanMode_StillAsksAndKeepsTheMode()
    {
        var accessor = new MutableCliPermissionPolicy(PermissionMode.AcceptEdits);
        var person = new Person(steps => new(true, steps));

        await Exit(accessor, person, Plan);

        Assert.NotNull(person.Asked);
        Assert.Equal(PermissionMode.AcceptEdits, accessor.Mode);
    }

    private static Task<string> Exit(IPermissionModeAccessor accessor, IToolConfirmationHandler person, string input) =>
        new ExitPlanModeTool(accessor, person).ExecuteAsync(Json(input));

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    private sealed class Person(Func<IReadOnlyList<string>, PlanAnswer> answer) : IToolConfirmationHandler
    {
        public IReadOnlyList<string>? Asked { get; private set; }

        public Task<ConfirmationDecision> RequestConfirmationAsync(string toolName, JsonElement input, CancellationToken ct) => throw new NotSupportedException();

        public Task<PlanAnswer?> RequestPlanAsync(PlanRequest request, CancellationToken ct)
        {
            Asked = request.Steps;
            return Task.FromResult<PlanAnswer?>(answer(request.Steps));
        }
    }
}
