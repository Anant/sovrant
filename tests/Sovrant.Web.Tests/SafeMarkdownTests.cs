using Markdig;
using Sovrant.Web.Components.Shared;

namespace Sovrant.Web.Tests;

public sealed class SafeMarkdownTests
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions().MakeSafe().Build();

    [Theory]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("[x](JaVaScRiPt:alert(1))")]
    [InlineData("<javascript:alert(1)>")]
    [InlineData("![x](vbscript:msgbox)")]
    [InlineData("[x]: javascript:alert(1)\n\n[x]")]
    [InlineData("[x](https://a.test){onmouseover=\"alert(1)\"}")]
    [InlineData("# title {onclick=\"alert(1)\"}")]
    [InlineData("<img src=x onerror=alert(1)>")]
    public void ScriptCapableContent_DoesNotSurvive(string markdown)
    {
        var html = Markdown.ToHtml(markdown, Pipeline);

        Assert.DoesNotContain("href=\"javascript", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("src=\"vbscript", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onmouseover=\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick=\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img src=x", html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("[x](https://a.test/p?q=1)", "href=\"https://a.test/p?q=1\"")]
    [InlineData("[x](/chat/1)", "href=\"/chat/1\"")]
    [InlineData("[x](mailto:a@b.test)", "href=\"mailto:a@b.test\"")]
    public void OrdinaryLinks_AreKept(string markdown, string expected) =>
        Assert.Contains(expected, Markdown.ToHtml(markdown, Pipeline), StringComparison.Ordinal);
}
