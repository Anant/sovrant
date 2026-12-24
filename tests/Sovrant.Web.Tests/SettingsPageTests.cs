using Microsoft.Extensions.DependencyInjection;
using Sovrant.Runtime.Preferences;

namespace Sovrant.Web.Tests;

/// <summary>Phase 158 — Settings holds everything a person can set for themselves, and shows their own values.</summary>
[Collection(WebCollection.Name)]
public sealed class SettingsPageTests(WebFixture web)
{
    private static async Task<string> SettingsAsync(HttpClient browser) =>
        System.Net.WebUtility.HtmlDecode(await browser.GetStringAsync(new Uri("/settings", UriKind.Relative)));

    [Fact]
    public async Task EverySection_IsThere_AndAMemberSeesNoServerPathOrNeverAsk()
    {
        var html = await SettingsAsync(await web.SignedInAsync("sam.settings@example.com"));

        foreach (var section in new[] { "Profile", "Appearance", "Chat defaults", "Permissions", "Security", "About", "Folders Sovrant may use", "Remembered approvals" })
            Assert.Contains($">{section}</h2>", html, StringComparison.Ordinal);
        Assert.Contains("Change password", html, StringComparison.Ordinal);
        Assert.Contains(Sovrant.Runtime.Config.InstallInfo.Version, html, StringComparison.Ordinal);
        Assert.Contains("On the Sovrant server", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Never ask", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRoleInEachWorkspace_IsListed()
    {
        const string sam = "sam.roles@example.com";
        await web.EnsureUserAsync(sam);
        var workspaces = web.Services.GetRequiredService<Sovrant.Runtime.Workspaces.IWorkspaceService>();
        var team = await workspaces.CreateTeamWorkspaceAsync("Design team", "design-roles", "owner@example.com");
        await workspaces.AddMemberAsync(team.WorkspaceId, sam, Sovrant.Runtime.Workspaces.WorkspaceRole.Viewer);

        var settings = web.Services.GetRequiredService<Sovrant.Runtime.Workspaces.IWorkspaceSettingsStore>();
        await settings.SetAsync(team.WorkspaceId, Sovrant.Runtime.Workspaces.WorkspaceSettingsKeys.GeneralMaxTokens, "4096");

        Assert.Contains("Design team: Viewer · 4096 max tokens", await SettingsAsync(await web.SignedInAsync(sam)), StringComparison.Ordinal);

        var prefs = web.Services.GetRequiredService<IUserPreferenceStore>();
        await ChatDefaults.SaveMaxTokensAsync(prefs, sam, 2000);
        Assert.Equal(4096, (await ChatDefaults.LoadAsync(sam, prefs, settings, workspaceId: team.WorkspaceId)).MaxTokens);
        Assert.Equal(2000, (await ChatDefaults.LoadAsync(sam, prefs, settings, workspaceId: "ws-other")).MaxTokens);
    }

    [Fact]
    public async Task TheChosenName_IsOnTheRail_AndOnlyTheirs()
    {
        const string sam = "sam.named@example.com";
        var browser = await web.SignedInAsync(sam);
        Assert.Equal("sam.named", await web.RailNameAsync(browser));

        await PersonName.SetAsync(web.Services.GetRequiredService<IUserPreferenceStore>(), sam, "Sam Lee");

        Assert.Equal("Sam Lee", await web.RailNameAsync(browser));
        Assert.Contains("value=\"Sam Lee\"", await SettingsAsync(browser), StringComparison.Ordinal);
        Assert.Equal("priya.named", await web.RailNameAsync(await web.SignedInAsync("priya.named@example.com")));
    }

    [Fact]
    public async Task AfterChangingThePassword_SignInSaysSo()
    {
        var html = await web.NewBrowser().GetStringAsync(new Uri("/login?info=passwordchanged", UriKind.Relative));

        Assert.Contains("Your password is changed. Sign in with the new one.", html, StringComparison.Ordinal);
    }
}
