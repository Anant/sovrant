using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Sovrant.Desktop.Controls;
using Sovrant.Desktop.Views.Shared;
using Sovrant.Rendering;
using Sovrant.Runtime.Engine;
using Sovrant.Runtime.Workflows;
using Sovrant.Web.Components.Shared;

namespace Sovrant.Ui.Tests;

/// <summary>Phase 152: diagrams in replies and on the Workflows page, drawn the same in both apps.</summary>
public sealed partial class DiagramTests
{
    private const string Flow = "flowchart LR\n  usage[Usage events] --> engine[Price engine]\n  engine -- approve --> finance[Finance]";
    private const string Broken = "flowchart LR\n  usage[Usage events] --> engine[Price engine";

    [GeneratedRegex("src=\"data:image/svg\\+xml;base64,(?<svg>[^\"]+)\"")]
    private static partial Regex ImageSource();

    [Theory]
    [InlineData(Flow, "Diagram. Usage events to Price engine. Price engine to Finance: approve.")]
    [InlineData("sequenceDiagram\n  Ana->>Sovrant: Ask\n  Sovrant-->>Ana: Plan", "Ask")]
    [InlineData("pie title Cost\n  \"Model\" : 60\n  \"Search\" : 40", "Search")]
    [InlineData("flowchart LR\n  accTitle: Billing\n  accDescr: How a bill is made\n  a --> b", "Billing. How a bill is made")]
    public void Draws_For_Both_Themes_And_Puts_It_Into_Words(string source, string words)
    {
        var diagram = DiagramDrawer.Draw(source);

        Assert.Null(diagram.Problem);
        Assert.StartsWith("<svg", diagram.LightSvg, StringComparison.Ordinal);
        Assert.NotEqual(diagram.LightSvg, diagram.DarkSvg);
        Assert.Contains(words, diagram.Description, StringComparison.Ordinal);
        Assert.True(diagram is { Width: > 50, Height: > 20 });
    }

    [Theory]
    [InlineData(Broken, "This diagram has a mistake on line 2, so its source is shown instead.")]
    [InlineData("a picture of a cat", "This diagram isn't one Sovrant can read, so its source is shown instead.")]
    [InlineData("flowchart TD", "This diagram is empty, so its source is shown instead.")]
    [InlineData("", "This diagram isn't one Sovrant can read, so its source is shown instead.")]
    public void Says_Why_It_Cannot_Be_Drawn(string source, string problem)
    {
        var diagram = DiagramDrawer.Draw(source);

        Assert.Null(diagram.LightSvg);
        Assert.Equal(problem, diagram.Problem);
        Assert.NotNull(diagram.FixRequest);
    }

    [Fact]
    public void Says_When_It_Is_Too_Large()
    {
        var source = new StringBuilder("flowchart TD\n");
        for (var i = 0; i < 1_500; i++) source.Append("  n").Append(i).Append(" --> n").Append(i + 1).Append('\n');

        Assert.Equal("This diagram is too large to draw, so its source is shown instead.", DiagramDrawer.Draw(source.ToString()).Problem);
    }

    [Fact]
    public void Leaves_Out_Links_And_The_Models_Own_Colours()
    {
        var diagram = DiagramDrawer.Draw("flowchart LR\n  a[Start] --> b[\"<script>alert(1)</script>End\"]\n  click a \"https://example.com\"\n  style a fill:#ff0000");

        Assert.Null(diagram.Problem);
        foreach (var svg in new[] { diagram.LightSvg!, diagram.DarkSvg! })
        {
            Assert.DoesNotContain("example.com", svg, StringComparison.Ordinal);
            Assert.DoesNotContain("<script", svg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ff0000", svg, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void A_Box_Named_Click_Is_Kept() =>
        Assert.Contains("click to Done", DiagramDrawer.Draw("flowchart LR\n  click --> b[Done]").Description, StringComparison.Ordinal);

    [Fact]
    public void Web_Shows_The_Drawing_Only_As_An_Image()
    {
        var html = Web($"```mermaid\n{Flow}\n```");

        Assert.DoesNotContain("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 8", html, StringComparison.Ordinal);
        var images = ImageSource().Matches(html);
        Assert.Equal(2, images.Count);
        Assert.All(images, image => Assert.StartsWith("<svg", Encoding.UTF8.GetString(Convert.FromBase64String(image.Groups["svg"].Value)), StringComparison.Ordinal));
        Assert.Contains("alt=\"Diagram. Usage events to Price engine.", html, StringComparison.Ordinal);
        Assert.Contains("<pre hidden>", html, StringComparison.Ordinal);
        foreach (var action in new[] { "source", "copy", "download", "large" })
            Assert.Contains($"data-diagram=\"{action}\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Web_Shows_The_Source_Of_A_Broken_Diagram()
    {
        var html = Web($"```mermaid\n{Broken}\"><script>x</script>\n```");

        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("mistake on line 2", html, StringComparison.Ordinal);
        Assert.Contains("data-diagram=\"fix\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-diagram=\"download\"", html, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void A_Diagram_Is_Drawn_Once_It_Is_Complete()
    {
        Assert.Contains("Writing…", Web($"```mermaid\n{Flow}", arriving: true), StringComparison.Ordinal);
        Assert.Contains("<img", Web($"```mermaid\n{Flow}\n```\n", arriving: true), StringComparison.Ordinal);

        Assert.Empty(Desktop($"```mermaid\n{Flow}", arriving: true).GetVisualDescendants().OfType<DiagramCardView>());
        Assert.Single(Desktop($"```mermaid\n{Flow}\n```\n", arriving: true).GetVisualDescendants().OfType<DiagramCardView>());
    }

    [AvaloniaFact]
    public void Desktop_Shows_The_Drawing_And_Redraws_It_For_The_Other_Theme()
    {
        var presenter = Desktop($"```mermaid\n{Flow}\n```");
        var image = presenter.GetVisualDescendants().OfType<DiagramImage>().Single();
        var before = image.Source;

        Assert.True(image.IsEffectivelyVisible);
        Assert.True(image.Bounds is { Width: > 50, Height: > 20 });
        Assert.StartsWith("Diagram. Usage events", AutomationProperties.GetName(image), StringComparison.Ordinal);
        Assert.False(Button(presenter, DiagramCardText.AskForFix).IsEffectivelyVisible);

        Button(presenter, DiagramCardText.ShowSource).Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(image.IsEffectivelyVisible);
        Assert.True(Button(presenter, DiagramCardText.ShowDiagram).IsEffectivelyVisible);

        var window = (Window)TopLevel.GetTopLevel(presenter)!;
        window.RequestedThemeVariant = window.ActualThemeVariant == ThemeVariant.Light ? ThemeVariant.Dark : ThemeVariant.Light;
        Dispatcher.UIThread.RunJobs();
        Assert.NotSame(before, presenter.GetVisualDescendants().OfType<DiagramImage>().Single().Source);
    }

    [AvaloniaFact]
    public void Desktop_Asks_For_A_Fix_Only_Where_There_Is_A_Chat()
    {
        var reply = $"```mermaid\n{Broken}\n```";
        Assert.False(Button(Desktop(reply), DiagramCardText.AskForFix).IsEffectivelyVisible);

        string? asked = null;
        var button = Button(Desktop(reply, ask: new RelayCommand<string>(text => asked = text)), DiagramCardText.AskForFix);
        Assert.True(button.IsEffectivelyVisible);
        button.Command!.Execute(button.CommandParameter);
        Assert.Contains("Line 2", asked, StringComparison.Ordinal);
    }

    [Fact]
    public void Workflow_Steps_Show_How_Far_They_Have_Come()
    {
        RuntimeStep[] steps =
        [
            new(0, "Read \"the\" <code> & *notes* #1", "Known", RuntimeModelTier.Fast),
            new(1, "Change the price calculation in every place that still charges by seat and not by use", "Changed", RuntimeModelTier.Standard),
            new(2, "Report", "Written", RuntimeModelTier.Standard),
        ];
        var diagram = WorkflowDiagram.Draw(steps, new Dictionary<int, WorkflowStepProgress>
        {
            [0] = new(WorkflowStepState.Done, TimeSpan.FromSeconds(70)),
            [1] = new(WorkflowStepState.Running),
        });

        Assert.Null(diagram.Problem);
        Assert.Contains("1. Read &quot;the&quot; ‹code› &amp; *notes* #1", diagram.LightSvg, StringComparison.Ordinal);
        Assert.Contains("Done · 1m 10s", diagram.LightSvg, StringComparison.Ordinal);
        Assert.Contains("#4CAF50", diagram.LightSvg, StringComparison.Ordinal);
        Assert.EndsWith("Step 3, Report: Not started.", diagram.Description, StringComparison.Ordinal);
    }

    private static string Web(string reply, bool arriving = false) => string.Concat(new ReplyHtml().Render(reply, arriving));

    private static SafeMarkdownPresenter Desktop(string reply, bool arriving = false, RelayCommand<string>? ask = null)
    {
        var presenter = new SafeMarkdownPresenter { IsArriving = arriving, Markdown = reply, AskForFixCommand = ask };
        new Window { Width = 700, Height = 800, Content = presenter }.Show();
        Dispatcher.UIThread.RunJobs();
        return presenter;
    }

    private static Button Button(Visual root, string text) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == text);
}
