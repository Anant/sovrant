using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Sovrant.Desktop.ViewModels;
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
    public void A_view_may_use_only_its_own_integration_s_tools_that_allow_it()
    {
        var views = new IntegrationViews(new McpClientRegistry());
        views.Note("github", "close_issue", Meta("""{"ui":{"visibility":["app"]}}"""));
        views.Note("github", "delete_repo", Meta("""{"ui":{"visibility":["model"]}}"""));

        Assert.True(views.ViewMayCall("github", "close_issue"));
        Assert.False(views.ViewMayCall("github", "delete_repo"));
        Assert.False(views.ViewMayCall("github", "Bash"));
        Assert.False(views.ViewMayCall("other", "close_issue"));
        views.Forget("github");
        Assert.False(views.ViewMayCall("github", "close_issue"));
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

public sealed class DesktopViewCardTests
{
    private static readonly IntegrationView Board = new("github", "list_issues", "ui://github/board", "{}",
        """{"content":[{"type":"text","text":"</script><b>"}]}""");

    private static ViewCardViewModel Card(MemoryPrefs prefs, ViewDocument? page, string? unavailable = null) =>
        new(Board, (_, _) => Task.FromResult(page), prefs, "u1", unavailable);

    private static readonly ViewDocument Page = new("<p>\"Board\"</p>", [], []);

    [Fact]
    public async Task It_asks_first_and_loads_nothing_until_then()
    {
        var card = Card(new MemoryPrefs(), Page);

        await card.ShowIfAllowedAsync(IntegrationViewMode.Ask);

        Assert.Equal(ViewCardState.Asking, card.State);
        Assert.Null(card.Page);
    }

    [Fact]
    public async Task Always_for_an_integration_is_remembered()
    {
        var prefs = new MemoryPrefs();
        await Card(prefs, Page).AlwaysShowCommand.ExecuteAsync(null);
        var next = Card(prefs, Page);

        await next.ShowIfAllowedAsync(IntegrationViewMode.Ask);

        Assert.Equal(ViewCardState.Shown, next.State);
    }

    [Fact]
    public async Task A_page_that_cannot_be_read_leaves_the_text_answer()
    {
        var card = Card(new MemoryPrefs(), page: null);

        await card.ShowCommand.ExecuteAsync(null);

        Assert.Equal(ViewCardState.Failed, card.State);
    }

    [Fact]
    public async Task A_computer_without_a_web_view_is_told_why_and_is_not_asked()
    {
        var card = Card(new MemoryPrefs(), Page, "showing it needs WebKitGTK.");

        await card.ShowIfAllowedAsync(IntegrationViewMode.Always);

        Assert.Equal(ViewCardState.Unavailable, card.State);
        Assert.Contains("needs WebKitGTK", card.Words, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_view_s_request_waits_for_the_person()
    {
        var ran = false;
        var card = new ViewCardViewModel(Board, (_, _) => Task.FromResult<ViewDocument?>(Page), new MemoryPrefs(), "u1", null,
            async (_, _, _, approve) =>
            {
                ran = await approve(CancellationToken.None);
                return """{"content":[]}""";
            });
        await card.ShowCommand.ExecuteAsync(null);

        var answering = card.HandleAsync("""{"call":1,"name":"close_issue","arguments":"{}"}""");

        Assert.True(card.IsAskingToRun);
        Assert.Contains("busy", await card.HandleAsync("""{"call":2,"name":"close_issue","arguments":"{}"}"""), StringComparison.Ordinal);
        card.DenyRunCommand.Execute(null);
        Assert.StartsWith("window.sovrantReply(1,", await answering, StringComparison.Ordinal);
        Assert.False(ran);
        Assert.False(card.IsAskingToRun);
        Assert.Null(await card.HandleAsync("not a request"));
    }

    [Fact]
    public void The_page_keeps_the_view_in_a_sandboxed_frame_and_its_data_as_data()
    {
        var html = ViewHostPage.Build(Page, Board, dark: true);

        Assert.Contains("sandbox=\"allow-scripts\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("allow-same-origin", html, StringComparison.Ordinal);
        Assert.Contains("frame-src 'none'", html, StringComparison.Ordinal);
        Assert.DoesNotContain("</script><b>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<p>\"Board\"</p>", html, StringComparison.Ordinal);
    }
}
