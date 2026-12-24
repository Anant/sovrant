using Sovrant.Runtime.Governance;

namespace Sovrant.Runtime.Tests.Governance;

public sealed class CommandRulesTests
{
    private static GovernanceConfig Config(params CommandRule[] rules)
    {
        var config = new GovernanceConfig();
        foreach (var rule in rules)
            config.CommandRules.Add(rule);
        return config;
    }

    private static CommandTestOutcome Outcome(GovernanceConfig config, string command) => CommandRules.Test(config, command).Outcome;

    [Theory]
    [InlineData("npm publish")]
    [InlineData("npm  'publish' --tag next")]
    [InlineData("CI=1 timeout 60 npm publish")]
    [InlineData("npm --prefix app publish")]
    [InlineData("cd app && NPM.exe publish")]
    public void ARule_MatchesTheProgramAndSubcommand(string command) =>
        Assert.Equal(CommandTestOutcome.Blocked, Outcome(Config(new CommandRule("npm", "publish")), command));

    [Theory]
    [InlineData("npm test")]
    [InlineData("npm run publish")]
    [InlineData("yarn publish")]
    [InlineData("echo npm publish")]
    [InlineData("npm")]
    public void ARule_LeavesOtherCommandsAlone(string command) =>
        Assert.Equal(CommandTestOutcome.NoRule, Outcome(Config(new CommandRule("npm", "publish")), command));

    [Theory]
    [InlineData("--prod", "deploy --prod", true)]
    [InlineData("--env", "deploy --env=live", true)]
    [InlineData("-f", "deploy -xf", true)]
    [InlineData("-f --prod", "deploy --prod -f", true)]
    [InlineData("-f --prod", "deploy -f", false)]
    [InlineData("-f", "deploy --fast", false)]
    [InlineData("--prod", "deploy --production", false)]
    public void ARule_NeedsEveryFlag(string flags, string command, bool matches) =>
        Assert.Equal(matches ? CommandTestOutcome.Blocked : CommandTestOutcome.NoRule,
            Outcome(Config(new CommandRule("deploy", Flags: flags)), command));

    [Fact]
    public void ARule_CanCoverAWrapper() =>
        Assert.Equal(CommandTestOutcome.Blocked, Outcome(Config(new CommandRule("sudo")), "sudo -u root ls"));

    [Fact]
    public void Deny_BeatsAsk_WhateverTheOrder()
    {
        var ask = new CommandRule("npm", Action: CommandRuleAction.Ask);
        var deny = new CommandRule("npm", "publish");
        Assert.Equal(CommandTestOutcome.Blocked, Outcome(Config(ask, deny), "npm publish"));
        Assert.Equal(CommandTestOutcome.Asks, Outcome(Config(ask, deny), "npm test"));
        Assert.Equal(CommandTestOutcome.Blocked, Outcome(Config(ask), "npm test && rm -rf /"));
    }

    [Theory]
    [InlineData("delete-everything", "rm -rf ~")]
    [InlineData("delete-system-folder", "rm -r /etc")]
    [InlineData("force-push", "git push --force origin main")]
    [InlineData("reset-hard", "git reset --hard")]
    [InlineData("drop-data", "psql -c 'DROP TABLE users'")]
    [InlineData("open-permissions", "chmod 777 file")]
    [InlineData("erase-disk", "mkfs.ext4 /dev/sda1")]
    [InlineData("shut-down", "reboot")]
    [InlineData("fork-bomb", ":(){:|:&};:")]
    public void EveryBuiltInRule_BlocksUntilItIsSwitchedOff(string id, string command)
    {
        Assert.Contains(CommandRules.BuiltIn, r => r.Id == id);
        Assert.Equal(CommandTestOutcome.Blocked, Outcome(Config(), command));

        var off = Config();
        off.DisabledCommandRules.Add(id);
        Assert.Equal(CommandTestOutcome.NoRule, Outcome(off, command));
        if (id != "shut-down")
            Assert.Equal(CommandTestOutcome.Blocked, Outcome(off, "reboot")); // the others stay on
    }

    [Fact]
    public void BuiltInRules_AreAllCoveredAbove() => Assert.Equal(9, CommandRules.BuiltIn.Count);

    [Fact]
    public void BlockedCommands_StillApplyWhenTheMatchingBuiltInRuleIsOff()
    {
        var config = Config();
        config.DisabledCommandRules.Add("reset-hard");
        config.BlockedCommands.Add("git reset --hard");
        Assert.Equal(CommandTestOutcome.Blocked, Outcome(config, "git reset --hard"));
    }

    [Theory]
    [InlineData("standard", CommandTestOutcome.Warns)]
    [InlineData("strict", CommandTestOutcome.Blocked)]
    [InlineData("minimal", CommandTestOutcome.NoRule)]
    public void ATextMention_DependsOnTheLevel(string level, CommandTestOutcome expected)
    {
        var config = new GovernanceConfig { GovernanceLevelName = level };
        Assert.Equal(expected, Outcome(config, "grep shutdown log.txt"));
    }

    [Fact]
    public void Create_TidiesWhatWasTyped() =>
        Assert.Equal("docker compose down -v",
            CommandRule.Create(" docker ", " compose   down ", " -v ", CommandRuleAction.Deny, null).Matches);

    [Theory]
    [InlineData("")]
    [InlineData("npm publish")]
    public void ARuleWithoutASingleProgram_CannotBeSaved(string program)
    {
        var rule = new CommandRule(program);
        Assert.NotNull(rule.GetProblem());
        Assert.Throws<ArgumentException>(Config(rule).Validate);
    }
}
