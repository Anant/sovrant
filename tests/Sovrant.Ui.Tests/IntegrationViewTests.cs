using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Sovrant.Runtime.Mcp;
using Sovrant.Runtime.Mcp.Views;
using Sovrant.Web.Services;

namespace Sovrant.Ui.Tests;

public sealed class IntegrationViewTests
{
    private static readonly Dictionary<string, object?> NoArguments = [];

    private static JsonObject Meta(string json) => (JsonObject)JsonNode.Parse(json)!;

    private static CallToolResult Answer => new() { Content = [new TextContentBlock { Text = "4 open items" }] };

    private static TextResourceContents Page(string mime, string? meta = null) => new()
    {
        Uri = "ui://github/board",
        MimeType = mime,
        Text = "<p>Board</p>",
        Meta = meta is null ? null : Meta(meta),
    };

    [Fact]
    public void A_tool_with_a_view_offers_it_to_whoever_is_listening()
    {
        var views = new IntegrationViews(new McpClientRegistry());
        views.Note("github", "list_issues", Meta("""{"ui":{"resourceUri":"ui://github/board"}}"""));
        var listening = IntegrationViews.Listen();

        views.Answered("list_issues", NoArguments, Answer);

        Assert.Equal("github", listening.View!.Server);
        Assert.Equal("ui://github/board", listening.View.Address);
        Assert.Contains("4 open items", listening.View.ResultJson, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"ui":{"resourceUri":"https://example.com/page"}}""")]
    public void Only_an_integration_s_own_pages_count_as_views(string meta)
    {
        var views = new IntegrationViews(new McpClientRegistry());
        views.Note("github", "list_issues", Meta(meta));
        var listening = IntegrationViews.Listen();

        views.Answered("list_issues", NoArguments, Answer);

        Assert.Null(listening.View);
    }

    [Fact]
    public void A_tool_meant_only_for_the_view_is_not_offered_to_the_model()
    {
        var views = new IntegrationViews(new McpClientRegistry());

        Assert.False(views.Note("github", "close_issue", Meta("""{"ui":{"visibility":["app"]}}""")));
        Assert.True(views.Note("github", "list_issues", Meta("""{"ui":{"visibility":["model","app"]}}""")));
        Assert.True(views.Note("github", "search", meta: null));
    }

    [Fact]
    public void Only_a_view_page_is_accepted()
    {
        Assert.NotNull(IntegrationViews.Read(Page(IntegrationViews.MimeType)));
        Assert.Null(IntegrationViews.Read(Page("text/html")));
    }

    [Fact]
    public void A_view_is_closed_off_and_cannot_add_rules_of_its_own()
    {
        var document = IntegrationViews.Read(Page(IntegrationViews.MimeType,
            """{"ui":{"csp":{"connectDomains":["https://api.example.com","https://a.example.com; script-src *","*"],"resourceDomains":["https://*.example.com","data:"]}}}"""))!;

        Assert.Equal(["https://api.example.com"], document.ConnectDomains);
        Assert.Equal(["https://*.example.com"], document.ResourceDomains);
        var policy = IntegrationViews.Policy(document);
        Assert.StartsWith("sandbox allow-scripts; default-src 'none';", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("allow-same-origin", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("script-src *", policy, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, IntegrationViewMode.Ask)]
    [InlineData("nonsense", IntegrationViewMode.Ask)]
    [InlineData("off", IntegrationViewMode.Off)]
    [InlineData("always", IntegrationViewMode.Always)]
    public void Governance_asks_first_unless_told_otherwise(string? saved, IntegrationViewMode mode)
        => Assert.Equal(mode, IntegrationViews.ModeFrom(saved));

    [Fact]
    public void A_view_s_page_is_found_only_by_its_own_address()
    {
        var pages = new ViewPages();
        var address = pages.Add(new ViewDocument("<p>Board</p>", [], []));

        Assert.StartsWith("/view/", address, StringComparison.Ordinal);
        Assert.Equal("<p>Board</p>", pages.Find(address["/view/".Length..])!.Html);
        Assert.Null(pages.Find("0000"));
    }
}
