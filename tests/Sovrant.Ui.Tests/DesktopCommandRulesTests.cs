using System.Collections.Concurrent;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Sovrant.Desktop.ViewModels;
using Sovrant.Desktop.Views;
using Sovrant.Runtime.Governance;
using Sovrant.Runtime.Workspaces;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Phase 161: the command rules on Desktop Governance, with the real view and settings model.</summary>
public sealed class DesktopCommandRulesTests
{
    private sealed class MemorySettings : IWorkspaceSettingsStore
    {
        private readonly ConcurrentDictionary<string, string> _data = new(StringComparer.Ordinal);
        public Task<string?> GetGlobalAsync(string key, CancellationToken ct = default) => Task.FromResult(_data.GetValueOrDefault(key));
        public Task<string?> GetAsync(string workspaceId, string key, CancellationToken ct = default) => GetGlobalAsync(key, ct);
        public Task SetAsync(string workspaceId, string key, string value, CancellationToken ct = default) { _data[key] = value; return Task.CompletedTask; }
        public Task DeleteAsync(string workspaceId, string key, CancellationToken ct = default) { _data.TryRemove(key, out _); return Task.CompletedTask; }
        public Task<IReadOnlyDictionary<string, string>> GetAllAsync(string workspaceId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(_data, StringComparer.Ordinal));
    }

    private static void AddRule(GovernanceViewModel vm, string program, string subcommand, string action, string message = "")
    {
        vm.NewRuleProgram = program;
        vm.NewRuleSubcommand = subcommand;
        vm.NewRuleAction = action;
        vm.NewRuleMessage = message;
        vm.AddCommandRuleCommand.Execute(null);
    }

    private static CommandTestOutcome? Test(GovernanceViewModel vm, string command)
    {
        vm.TestCommandText = command;
        vm.TestCommandCommand.Execute(null);
        return vm.TestResult?.Outcome;
    }

    [Fact]
    public void AddingRemovingAndSwitching_SavesAtOnce()
    {
        var store = new MemorySettings();
        var vm = new GovernanceViewModel(store);
        Assert.Equal(CommandRules.BuiltIn.Count, vm.CommandRuleRows.Count);

        AddRule(vm, "npm", "publish", "Ask each time");
        vm.ToggleBuiltInRuleCommand.Execute(vm.CommandRuleRows.First(r => r.BuiltInId == "reset-hard"));

        var reopened = new GovernanceViewModel(store);
        Assert.Equal("npm publish", Assert.Single(reopened.CommandRuleRows, r => r.IsAdded).Matches);
        Assert.False(reopened.CommandRuleRows.First(r => r.BuiltInId == "reset-hard").IsOn);

        reopened.RemoveCommandRuleCommand.Execute(reopened.CommandRuleRows.First(r => r.IsAdded));
        Assert.Empty(GovernanceConfig.Load(store).CommandRules);
    }

    [Fact]
    public void ARuleThatCannotWork_IsNotAdded_AndSaysWhy()
    {
        var vm = new GovernanceViewModel(new MemorySettings());

        AddRule(vm, "", "publish", "Deny");
        Assert.NotEmpty(vm.RuleProblem);
        AddRule(vm, "npm", "publish", "Deny");
        Assert.Empty(vm.RuleProblem);
        AddRule(vm, "npm", "publish", "Ask each time");
        Assert.NotEmpty(vm.RuleProblem);

        Assert.Single(vm.CommandRuleRows, r => r.IsAdded);
    }

    [Fact]
    public void AlwaysAllowedCommands_AreCheckedAndSaved()
    {
        var store = new MemorySettings();
        var vm = new GovernanceViewModel(store);

        vm.AlwaysAllowed.NewLocation = "npm install";
        vm.AlwaysAllowed.AddCommand.Execute(null);
        Assert.NotEmpty(vm.AlwaysAllowed.Problem);
        vm.AlwaysAllowed.NewLocation = "npm test";
        vm.AlwaysAllowed.AddCommand.Execute(null);

        Assert.Equal(["npm test"], new GovernanceViewModel(store).AlwaysAllowed.Items);
        vm.AlwaysAllowed.RemoveCommand.Execute("npm test");
        Assert.Empty(GovernanceConfig.Load(store).AlwaysAllowedCommands);
    }

    [Fact]
    public void ChangingOtherSettings_KeepsTheRules()
    {
        var store = new MemorySettings();
        var vm = new GovernanceViewModel(store);
        AddRule(vm, "npm", "publish", "Deny");

        vm.SelectedLevel = "Strict";

        Assert.Single(GovernanceConfig.Load(store).CommandRules);
    }

    [Fact]
    public void TheFolderLimit_StartsOff_AndTurningItOffKeepsTheLocations()
    {
        var store = new MemorySettings();
        var vm = new GovernanceViewModel(store);
        Assert.True(vm.IsFolderLimitOff);

        vm.SetFolderLimitCommand.Execute(null);
        Assert.True(vm.HasNoLocations);
        vm.AllowedLocations.NewLocation = "work";
        vm.AllowedLocations.AddCommand.Execute(null);
        Assert.NotEmpty(vm.AllowedLocations.Problem);
        vm.AllowedLocations.NewLocation = @"C:\Projects\**";
        vm.AllowedLocations.AddCommand.Execute(null);
        Assert.Equal(FolderOutcome.NotAllowed, Try(vm, @"D:\a.txt"));
        Assert.True(GovernanceConfig.Load(store).HasFolderLimit);

        vm.TurnOffFolderLimitCommand.Execute(null);
        Assert.Equal(FolderOutcome.Allowed, Try(vm, @"D:\a.txt"));
        Assert.Equal(FolderOutcome.SystemFolder, Try(vm, @"C:\Windows\a.txt"));

        var reopened = new GovernanceViewModel(store);
        Assert.True(reopened.IsFolderLimitOff);
        Assert.Equal(@"C:\Projects\**", Assert.Single(reopened.AllowedLocations.Items));
    }

    private static FolderOutcome? Try(GovernanceViewModel vm, string path)
    {
        vm.PathToTry = path;
        vm.TryPathCommand.Execute(null);
        return vm.PathResult?.Outcome;
    }

    [AvaloniaFact]
    public void TheScreen_ShowsTheRules_AndTestsACommand()
    {
        var vm = new GovernanceViewModel(new MemorySettings());
        AddRule(vm, "npm", "publish", "Ask each time", "Releases go through the release manager.");
        Assert.Equal(CommandTestOutcome.Asks, Test(vm, "npm publish"));
        Assert.Equal(CommandTestOutcome.Blocked, Test(vm, "sh -c \"rm  -rf /\""));

        var window = new Window { Width = 1000, Height = 1250, Content = new GovernanceView { DataContext = vm } };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var texts = window.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.Contains("Delete everything", texts);
            Assert.Contains("npm publish", texts);
            Assert.Contains("Releases go through the release manager.", texts);
            Assert.Contains("Blocked", texts);
            if (Environment.GetEnvironmentVariable("SOVRANT_UI_SHOT_DIR") is { Length: > 0 } dir)
                window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "desktop-rules.png"), PngBitmapEncoderOptions.Default);
        }
        finally
        {
            window.Close();
        }
    }
}
