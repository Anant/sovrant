using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Sovrant.Api.Config;
using Sovrant.Desktop;
using Sovrant.Desktop.Adapters;
using Sovrant.Desktop.Controls;
using Sovrant.Desktop.ViewModels;
using Sovrant.Desktop.Views;
using Sovrant.Runtime.Auth;
using Sovrant.Runtime.Config;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Permissions;
using Sovrant.Runtime.Preferences;
using Sovrant.Runtime.Projects;
using Sovrant.Runtime.Providers;
using Sovrant.Runtime.Session;
using Sovrant.Runtime.Workspaces;
using Xunit;

namespace Sovrant.Ui.Tests;

/// <summary>Phase 158 — Settings on Desktop: each control saves its own value, and only the password has a dialog.</summary>
public sealed class DesktopSettingsTests
{
    private sealed class Mode : IPermissionModeAccessor
    {
        PermissionMode IPermissionModeAccessor.Mode { get; set; } = PermissionMode.Default;
    }

    private static async Task SettleAsync()
    {
        for (var i = 0; i < 15; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
    }

    private static async Task<SettingsViewModel> OpenAsync(MemoryPrefs prefs, SovrantConfig? config = null, IIdentityService? identity = null)
    {
        config ??= new SovrantConfig { MaxTokens = 9000 };
        var context = new ActiveContextViewModel(Empty<IWorkspaceService>.Create(), Empty<IProjectService>.Create(), Empty<IPrincipalAccessor>.Create());
        var sidebar = new SidebarViewModel(Empty<ISessionStore>.Create(), config, context, prefs, Empty<IProviderProfileStore>.Create(), Empty<ICredentialStore>.Create());
        var vm = new SettingsViewModel(config, new Mode(), sidebar, new MutableAuthProvider(""), Empty<IHttpClientFactory>.Create(), prefs,
            Empty<IProviderProfileStore>.Create(), Empty<ICredentialStore>.Create(), identity: identity);
        await SettleAsync();
        return vm;
    }

    private static Task<string?> SavedAsync(MemoryPrefs prefs, string key) => prefs.GetAsync(App.SovrantUserId, key);

    [AvaloniaFact]
    public async Task EachChange_SavesOnlyItsOwnValue_AndIsThereNextTime()
    {
        var prefs = new MemoryPrefs();
        await prefs.SetAsync(App.SovrantUserId, UserPreferenceKeys.Model, "picked-in-chat");
        var config = new SovrantConfig { MaxTokens = 9000 };
        var vm = await OpenAsync(prefs, config);
        Assert.Equal("9000", vm.MaxTokensText);
        Assert.Single(await prefs.GetAllAsync(App.SovrantUserId)); // opening the page saves nothing

        vm.MaxTokensText = "4096";
        vm.IntentCheck = false;
        vm.WebSearch = vm.WebSearches.First(w => w.Value == WebSearchBackend.Off);
        vm.Permission = vm.Permissions.First(p => p.Value == PermissionMode.AcceptEdits);
        await SettleAsync();

        Assert.Equal("picked-in-chat", await SavedAsync(prefs, UserPreferenceKeys.Model));
        Assert.Equal(5, (await prefs.GetAllAsync(App.SovrantUserId)).Count);
        Assert.Equal(4096, config.MaxTokens);
        Assert.Equal(WebSearchBackend.Off, config.WebSearchOverride);
        Assert.Equal(PermissionMode.AcceptEdits, config.PermissionMode);

        var again = await OpenAsync(prefs);
        Assert.Equal("4096", again.MaxTokensText);
        Assert.False(again.IntentCheck);
        Assert.Equal(WebSearchBackend.Off, again.WebSearch!.Value);
    }

    [AvaloniaFact]
    public async Task MaxTokens_ThatIsNotANumber_IsPutBack_AndSaidSo()
    {
        var prefs = new MemoryPrefs();
        var vm = await OpenAsync(prefs);

        vm.MaxTokensText = "lots";
        await SettleAsync();

        Assert.Equal("9000", vm.MaxTokensText);
        Assert.Contains("whole number", vm.GeneralProblem, StringComparison.Ordinal);
        Assert.Null(await SavedAsync(prefs, UserPreferenceKeys.MaxTokens));

        vm.MaxTokensText = "5";
        await SettleAsync();
        Assert.Equal(ChatDefaults.MinTokens.ToString(System.Globalization.CultureInfo.InvariantCulture), vm.MaxTokensText);
        Assert.Empty(vm.GeneralProblem);
    }

    [AvaloniaFact]
    public async Task ThePasswordDialog_KeepsItsErrors_AndSignsOutOnlyWhenChanged()
    {
        var wrong = Empty<IIdentityService>.With(nameof(IIdentityService.ChangePasswordAsync),
            Task.FromException(new UnauthorizedAccessException("Current password is incorrect.")));
        var vm = await OpenAsync(new MemoryPrefs(), identity: wrong);
        string? notice = null;
        vm.SignInAgain = n => { notice = n; return Task.CompletedTask; };

        vm.OpenPasswordCommand.Execute(null);
        Assert.False(vm.ChangePasswordCommand.CanExecute(null));
        (vm.CurrentPassword, vm.NewPassword, vm.NewPasswordAgain) = ("old", "password-two", "password-2");
        await vm.ChangePasswordCommand.ExecuteAsync(null);
        Assert.Equal("The two new passwords don't match.", vm.PasswordProblem);

        vm.NewPasswordAgain = "password-two";
        await vm.ChangePasswordCommand.ExecuteAsync(null);
        Assert.Equal("Current password is incorrect.", vm.PasswordProblem);
        Assert.True(vm.IsPasswordOpen);
        Assert.Null(notice);

        vm.ClosePasswordCommand.Execute(null);
        Assert.Empty(vm.CurrentPassword + vm.NewPassword + vm.NewPasswordAgain);

        var right = await OpenAsync(new MemoryPrefs(), identity: Empty<IIdentityService>.With(nameof(IIdentityService.ChangePasswordAsync), Task.CompletedTask));
        right.SignInAgain = n => { notice = n; return Task.CompletedTask; };
        right.OpenPasswordCommand.Execute(null);
        (right.CurrentPassword, right.NewPassword, right.NewPasswordAgain) = ("old", "password-two", "password-two");
        await right.ChangePasswordCommand.ExecuteAsync(null);
        Assert.False(right.IsPasswordOpen);
        Assert.Equal("Your password is changed. Sign in with the new one.", notice);
    }

    [AvaloniaFact]
    public async Task ThePage_ShowsEverySection()
    {
        var vm = await OpenAsync(new MemoryPrefs());
        var window = new Window { Width = 980, Height = 350, Content = new SettingsView { DataContext = vm } };
        window.Show();
        try
        {
            window.CaptureRenderedFrame()?.Dispose();
            var texts = window.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            foreach (var section in new[] { "Profile", "Appearance", "Chat defaults", "Permissions", "Security", "About" })
                Assert.Contains(section, texts);
            Assert.Contains(InstallInfo.Version, texts);
            Assert.DoesNotContain("New password again", texts);

            // The last section can be scrolled fully into view.
            var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is StackPanel);
            scroller.ScrollToEnd();
            await SettleAsync();
            var cards = window.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("gsection") && b.IsEffectivelyVisible).ToList();
            var bottom = cards.Max(b => b.TranslatePoint(new Point(0, b.Bounds.Height), window)!.Value.Y);
            Assert.True(bottom <= window.Height, $"The last section ends at {bottom}, below the window ({window.Height}); extent {scroller.Extent}, viewport {scroller.Viewport}, offset {scroller.Offset}");

            // Each column stacks on its own: no card is stretched or pushed down to line up with the one beside it.
            var columns = cards.Select(b => b.Parent).OfType<StackPanel>().Where(p => p.Parent is AutoGridPanel).Distinct().ToList();
            Assert.Equal(2, columns.Count);
            foreach (var column in columns)
            {
                var stack = column.Children.Where(c => c.IsVisible).ToList();
                Assert.All(stack, card => Assert.Equal(card.DesiredSize.Height, card.Bounds.Height, 1.0));
                Assert.All(stack.Zip(stack.Skip(1)), pair => Assert.Equal(16, pair.Second.Bounds.Top - pair.First.Bounds.Bottom, 1.0));
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ManyWorkspaces_ShowThreeUntilShowAll()
    {
        var vm = await OpenAsync(new MemoryPrefs());
        vm.SetWorkspaces([new("One", "Owner"), new("Two", "Member"), new("Three", "Member")]);
        Assert.False(vm.HasMoreWorkspaces);

        vm.SetWorkspaces([new("One", "Owner"), new("Two", "Member"), new("Three", "Member"), new("Four", "Viewer"), new("Five", "Member")]);
        Assert.True(vm.HasMoreWorkspaces);
        Assert.Equal("Show all 5", vm.WorkspaceToggleText);
        Assert.DoesNotContain("Four", vm.WorkspaceRoles);

        vm.ToggleWorkspacesCommand.Execute(null);
        Assert.Contains("Five: Member", vm.WorkspaceRoles);
        Assert.Equal("Show fewer", vm.WorkspaceToggleText);
    }

    [AvaloniaFact]
    public void ReduceMotion_TurnsTheAnimatedStylesOff()
    {
        var window = new Window();
        try
        {
            ThemePreference.ApplyReduceMotion(true);
            ThemePreference.ShowMotion(window);
            Assert.DoesNotContain("motion", window.Classes);
        }
        finally { ThemePreference.ApplyReduceMotion(false); }

        ThemePreference.ShowMotion(window);
        Assert.Contains("motion", window.Classes);
    }
}
