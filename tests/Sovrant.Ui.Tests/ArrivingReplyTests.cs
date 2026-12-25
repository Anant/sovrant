using System.Net;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Sovrant.Desktop.Controls;
using Sovrant.Rendering;
using Sovrant.Web.Components.Shared;

namespace Sovrant.Ui.Tests;

/// <summary>Replies are formatted while they arrive, in both apps, for the same sample reply.</summary>
public sealed partial class ArrivingReplyTests
{
    [GeneratedRegex("<pre>.*?</pre>", RegexOptions.Singleline)]
    private static partial Regex CodeHtml();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    [Fact]
    public void Web_Never_Shows_Raw_Marks_While_A_Reply_Arrives()
    {
        var reply = new ReplyHtml();
        for (var length = 1; length <= SampleReplies.Full.Length; length++)
        {
            var html = string.Concat(reply.Render(SampleReplies.Full[..length], arriving: true));
            var text = WebUtility.HtmlDecode(Tags().Replace(CodeHtml().Replace(html, ""), ""));
            AssertNoRawMarks(text, length);
        }
    }

    [AvaloniaFact]
    public void Desktop_Never_Shows_Raw_Marks_While_A_Reply_Arrives()
    {
        var presenter = Draw("", arriving: true);
        for (var length = 1; length <= SampleReplies.Full.Length; length++)
        {
            Redraw(presenter, SampleReplies.Full[..length]);
            var text = string.Join('\n', Texts(presenter).Where(t => t.LineHeight is double.NaN).Select(TextOf)); // code has a line height
            AssertNoRawMarks(text, length);
        }

        // Block by block, the result is the same as drawing the whole reply once.
        presenter.IsArriving = false;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Texts(Draw(SampleReplies.Full, arriving: false)).Select(TextOf), Texts(presenter).Select(TextOf));
    }

    [Fact]
    public void Web_Replaces_Only_The_Last_Block()
    {
        var reply = new ReplyHtml();
        var before = reply.Render("# One\n\nTwo\n\nThr", arriving: true);
        var after = reply.Render("# One\n\nTwo\n\nThree", arriving: true);

        Assert.Equal(3, after.Count);
        Assert.Equal(before.Take(2), after.Take(2));
        Assert.NotEqual(before[2], after[2]);
    }

    [Fact]
    public void Web_Code_Card_Says_Writing_Until_It_Is_Complete()
    {
        var arriving = string.Concat(new ReplyHtml().Render("```csharp\nvar a = 1;", arriving: true));
        Assert.Contains("Writing…", arriving, StringComparison.Ordinal);
        Assert.DoesNotContain("data-copy-code", arriving, StringComparison.Ordinal);

        foreach (var (text, stillArriving) in new[] { ("```csharp\nvar a = 1;\n```\n", true), ("```csharp\nvar a = 1;", false) })
        {
            var complete = string.Concat(new ReplyHtml().Render(text, stillArriving));
            Assert.DoesNotContain("Writing…", complete, StringComparison.Ordinal);
            Assert.Contains("data-copy-code", complete, StringComparison.Ordinal);
            Assert.Contains("<span class=\"n\">1</span>", complete, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("```\"><script>alert(1)</script>\nx\n```")]
    [InlineData("```html\n<script>alert(1)</script>\n```")]
    [InlineData("<script>alert(1)</script>")]
    public void Web_Shows_Html_In_A_Reply_As_Text(string markdown) =>
        Assert.DoesNotContain("<script", string.Concat(new ReplyHtml().Render(markdown, arriving: false)), StringComparison.OrdinalIgnoreCase);

    [AvaloniaFact]
    public void Desktop_Keeps_The_Controls_Of_Finished_Blocks()
    {
        var presenter = Draw("# One\n\nTwo\n\nThr", arriving: true);
        var before = Blocks(presenter);

        Redraw(presenter, "# One\n\nTwo\n\nThree");
        var after = Blocks(presenter);

        Assert.Equal(3, after.Count);
        Assert.Same(before[0], after[0]);
        Assert.Same(before[1], after[1]);
        Assert.NotSame(before[2], after[2]);
    }

    [AvaloniaFact]
    public void Desktop_Code_Card_Says_Writing_Until_It_Is_Complete()
    {
        var arriving = Draw("```csharp\nvar a = 1;", arriving: true);
        Assert.Contains(arriving.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Writing…");
        Assert.DoesNotContain(arriving.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, "Copy"));

        var complete = Draw("```csharp\nvar a = 1;", arriving: false);
        Assert.DoesNotContain(complete.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Writing…");
        Assert.Contains(complete.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, "Copy"));
        Assert.True(Texts(complete).Single().Inlines!.OfType<Run>().Select(r => r.Foreground).Distinct().Count() > 1);
    }

    [AvaloniaFact]
    public void Both_Apps_Show_The_Same_Words()
    {
        var html = string.Concat(new ReplyHtml().Render(SampleReplies.Full, arriving: false));
        var web = Words(WebUtility.HtmlDecode(Tags().Replace(html, " ")));
        var desktop = Words(string.Join(' ', Texts(Draw(SampleReplies.Full, arriving: false)).Select(TextOf)));

        // The web app writes the language, the button and the spaces around bold words as separate text.
        Assert.Equal(web.Replace("csharpCopy", "", StringComparison.Ordinal), desktop);
    }

    [AvaloniaTheory]
    [InlineData("[x](file:///etc/hosts)")]
    [InlineData("[x](/etc/hosts)")]
    [InlineData("[x](javascript:alert(1))")]
    public void Desktop_Shows_Other_Links_As_Plain_Words(string markdown)
    {
        var presenter = Draw(markdown, arriving: false);

        Assert.Empty(presenter.GetVisualDescendants().OfType<Button>());
        Assert.Equal("x", TextOf(Texts(presenter).Single()));
    }

    private static string Words(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    private static void AssertNoRawMarks(string text, int length)
    {
        var mark = SampleReplies.RawMarks.FirstOrDefault(m => text.Contains(m, StringComparison.Ordinal));
        Assert.True(mark is null, $"'{mark}' is visible after {length} characters: …{SampleReplies.Full[Math.Max(0, length - 40)..length]}\nshown: {text}");
    }

    private static SafeMarkdownPresenter Draw(string text, bool arriving)
    {
        var presenter = new SafeMarkdownPresenter { IsArriving = arriving, Markdown = text };
        new Window { Width = 600, Height = 800, Content = presenter }.Show();
        Dispatcher.UIThread.RunJobs();
        return presenter;
    }

    /// <summary>Draws now: while a reply arrives, a changed text alone waits for the next redraw.</summary>
    private static void Redraw(SafeMarkdownPresenter presenter, string text)
    {
        presenter.IsArriving = false;
        presenter.Markdown = text;
        presenter.IsArriving = true;
        Dispatcher.UIThread.RunJobs();
    }

    private static List<Control> Blocks(SafeMarkdownPresenter presenter) => [.. ((StackPanel)presenter.Content!).Children];

    private static IEnumerable<SelectableTextBlock> Texts(SafeMarkdownPresenter presenter) =>
        presenter.GetVisualDescendants().OfType<SelectableTextBlock>();

    private static string TextOf(TextBlock block) => TextOf(block.Inlines!);

    private static string TextOf(InlineCollection inlines) => string.Concat(inlines.Select(inline => inline switch
    {
        Run run => run.Text,
        Span span => TextOf(span.Inlines),
        InlineUIContainer { Child: Button { Content: string words } } => words,
        _ => string.Empty,
    }));
}
