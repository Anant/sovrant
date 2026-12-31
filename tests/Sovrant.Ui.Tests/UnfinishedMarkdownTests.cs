using Sovrant.Rendering;

namespace Sovrant.Ui.Tests;

/// <summary>A reply that is still arriving is read as if its last words were complete.</summary>
public sealed class UnfinishedMarkdownTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("Plain words", "Plain words")]
    [InlineData("a **bo", "a **bo**")]
    [InlineData("a **bold*", "a **bold**")]
    [InlineData("a **", "a")]
    [InlineData("a **bold** and", "a **bold** and")]
    [InlineData("***both", "***both***")]
    [InlineData("**bold *and italic", "**bold *and italic***")]
    [InlineData("**over\ntwo lines", "**over\ntwo lines**")]
    [InlineData("use `Pri", "use `Pri`")]
    [InlineData("use `", "use")]
    [InlineData("**`Pri", "**`Pri`**")]
    [InlineData("see [the do", "see the do")]
    [InlineData("see [the docs]", "see the docs")]
    [InlineData("see [the docs](https://exa", "see the docs")]
    [InlineData("see [the docs](https://a.test) now", "see [the docs](https://a.test) now")]
    [InlineData("a picture ![alt](https://exa", "a picture")]
    [InlineData("snake_case and __init", "snake_case and __init__")]
    [InlineData("3 * 4 = 12", "3 * 4 = 12")]
    [InlineData("about ~5 minutes", "about ~5 minutes")]
    [InlineData(@"an escaped \*star", @"an escaped \*star")]
    [InlineData("Title\n--", "Title\n")]
    [InlineData("##", "")]
    [InlineData("- one\n-", "- one\n")]
    [InlineData("- **one", "- **one**")]
    [InlineData("- **one\n- two", "- **one\n- two")]
    [InlineData("| a | b", "")]
    [InlineData("| a | b |\n", "| a | b |\n|---|---|")]
    [InlineData("| a | b |\n|--", "| a | b |\n|---|---|")]
    [InlineData("| a | b |\n|---|---|\n| **x", "| a | b |\n|---|---|\n| **x**")]
    [InlineData("```cs\nvar a = \"**", "```cs\nvar a = \"**")]
    [InlineData("```cs\nvar a;\n``", "```cs\nvar a;")]
    [InlineData("```cs\nvar a;\n```", "```cs\nvar a;\n```")]
    [InlineData("``", "")]
    public void The_Unfinished_End_Is_Completed_Or_Left_Out(string arriving, string expected) =>
        Assert.Equal(expected, UnfinishedMarkdown.Tidy(arriving));

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("mailto:alex@example.com", true)]
    [InlineData("/etc/hosts", false)]
    [InlineData("file:///etc/hosts", false)]
    [InlineData("notes.txt", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_Web_And_Mail_Links_Leave_The_App(string? link, bool expected) =>
        Assert.Equal(expected, SafeMarkdown.CanOpenOutsideBrowser(link));
}
