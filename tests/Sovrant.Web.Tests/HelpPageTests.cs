namespace Sovrant.Web.Tests;

/// <summary>Phase 160 — Help over HTTP: every view has its own address, and members never get the admin topics.</summary>
[Collection(WebCollection.Name)]
public sealed class HelpPageTests(WebFixture web)
{
    private static async Task<string> GetAsync(HttpClient browser, string path) =>
        System.Net.WebUtility.HtmlDecode(await browser.GetStringAsync(new Uri(path, UriKind.Relative)));

    [Fact]
    public async Task Member_SeesHelpInTheRail_AndNoAdminTopics()
    {
        var sam = await web.SignedInAsync("sam.help@example.com");

        var home = await GetAsync(sam, "/help");
        Assert.Contains("How can we help?", home, StringComparison.Ordinal);
        Assert.Contains("Read everything", home, StringComparison.Ordinal);
        Assert.Contains("managed by your admin", home, StringComparison.Ordinal);
        Assert.DoesNotContain("Models and workspaces", home, StringComparison.Ordinal);

        var everything = await GetAsync(sam, "/help?view=all");
        Assert.Contains("Choose a model", everything, StringComparison.Ordinal);
        Assert.Contains("I cannot find a conversation", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("Add a model provider", everything, StringComparison.Ordinal);

        // Naming an admin topic in the address doesn't get round it.
        Assert.DoesNotContain("Add a model provider", await GetAsync(sam, "/help?topic=providers"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATopicAddress_ShowsItsHowTos_WithAButtonToTheScreen()
    {
        var sam = await web.SignedInAsync("sam.topic@example.com");

        var topic = await GetAsync(sam, "/help?topic=agents");

        Assert.Contains("Chat with an agent", topic, StringComparison.Ordinal);
        Assert.Contains("href=\"/agents\">Open Agents", topic, StringComparison.Ordinal);
    }
}
