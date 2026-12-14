using Sovrant.Desktop.ViewModels;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Phase 153: a member (who cannot edit skills) can still use one in a chat, as on Web; the chat starts with the skill's trigger.</summary>
public sealed class SkillUseInChatTests
{
    [Theory]
    [InlineData("/adr", "/adr ")]
    [InlineData("  /review ", "/review ")]
    public void TheSeed_IsTheTriggerAndASpace(string trigger, string expected) =>
        Assert.Equal(expected, SkillsViewModel.ChatSeedFor(trigger));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("(none)")]
    public void ASkillWithoutATrigger_HasNothingToSeed(string? trigger) =>
        Assert.Null(SkillsViewModel.ChatSeedFor(trigger));
}
