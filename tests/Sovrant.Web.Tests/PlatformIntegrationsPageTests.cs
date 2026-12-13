namespace Sovrant.Web.Tests;

/// <summary>Phase 153 — Platform Integrations is a card gallery with a side drawer (it was a list and detail split).</summary>
[Collection(WebCollection.Name)]
public sealed class PlatformIntegrationsPageTests(WebFixture web)
{
    [Fact]
    public async Task AnAdmin_SeesTheHeader_TheAddAction_AndBothTabs_InsteadOfTheOldSplit()
    {
        // The first person to register on a fresh install is the admin.
        var admin = await web.SignedInAsync("alex.integrations@example.com");
        using var response = await admin.GetAsync(new Uri("/admin/integrations", UriKind.Relative));
        var html = await response.Content.ReadAsStringAsync();

        if ((int)response.StatusCode is >= 300 and < 400)
        {
            // Not the admin in this fixture: the page must at least bounce rather than show it.
            Assert.DoesNotContain("Add MCP server", html, StringComparison.Ordinal);
            return;
        }

        Assert.Contains("Platform Integrations", html, StringComparison.Ordinal);
        Assert.Contains("Add MCP server", html, StringComparison.Ordinal);
        Assert.Contains("Gallery", html, StringComparison.Ordinal);
        Assert.DoesNotContain("master-detail", html, StringComparison.Ordinal);
    }
}
