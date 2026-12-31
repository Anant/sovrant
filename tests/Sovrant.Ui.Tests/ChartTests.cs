using Sovrant.Rendering.Charts;
using Sovrant.Runtime.Conversation;
using Sovrant.Web.Components.Shared;

namespace Sovrant.Ui.Tests;

public sealed class ChartTests
{
    private static ReplyChart Read(string source) => Assert.IsType<ReplyChart>(ChartReader.Read(source));

    [Fact]
    public void The_example_the_model_is_given_reads_as_a_chart()
    {
        var chart = Read(ChartPrompt.Example);

        Assert.True(chart.IsDrawn);
        Assert.Equal(ChartKind.Columns, chart.Kind);
        Assert.Equal(["Jul", "Aug"], chart.Labels);
        Assert.Equal(["Current pricing", "Usage-based"], chart.Series.Select(s => s.Name));
        Assert.Equal("$25,700", chart.Figures[0].Value);
        Assert.Equal("$13,100", chart.Cell(0, 1));
    }

    [Theory]
    [InlineData("root = Script(\"alert(1)\")")]
    [InlineData("root = BarChart(\"T\", [\"a\"], [])")]
    [InlineData("root = BarChart(\"T\", [\"a\", \"b")]
    [InlineData("just some words")]
    [InlineData("")]
    public void Anything_else_is_not_a_chart(string source) => Assert.Null(ChartReader.Read(source));

    [Theory]
    [InlineData("[a, a, a, a]", "[1, 2]", ChartText.TooManySeries)]
    [InlineData("[a]", "[1]", ChartText.CannotDraw)]
    [InlineData("[a]", "[1, 2, 3]", ChartText.CannotDraw)]
    public void Numbers_that_cannot_be_drawn_are_a_table_that_says_why(string series, string values, string problem)
    {
        var chart = Read($"root = LineChart(\"T\", [\"a\", \"b\"], {series})\na = Series(\"A\", {values})");

        Assert.False(chart.IsDrawn);
        Assert.Equal(problem, chart.Problem);
    }

    private static string Web(string reply, bool arriving = false) => string.Concat(new ReplyHtml().Render(reply, arriving));

    [Fact]
    public void A_web_reply_shows_the_card_with_the_figures_above_the_plot()
    {
        var html = Web($"Here.\n\n```openui\n{ChartPrompt.Example}\n```");

        Assert.True(html.IndexOf("$25,700", StringComparison.Ordinal) < html.IndexOf("ch-plot", StringComparison.Ordinal));
        Assert.Contains("data-chart=\"table\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("code-block-wrapper", html, StringComparison.Ordinal);
    }

    [Fact]
    public void A_web_reply_shows_a_half_written_chart_as_writing_and_a_refused_one_as_code()
    {
        Assert.Contains("Writing…", Web("```openui\nroot = BarCh", arriving: true), StringComparison.Ordinal);
        Assert.Contains("code-block-wrapper", Web("```openui\nroot = Script(\"x\")\n```"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_table_the_model_is_given_reads_as_a_table_with_its_figures()
    {
        var table = Read(ChartPrompt.TableExample);

        Assert.Equal(ChartKind.Table, table.Kind);
        Assert.False(table.IsDrawn);
        Assert.Equal(["Plan", "Price a month", "Seats"], table.Headers);
        Assert.Equal(["Team", "$12", "25"], table.TableRows[1]);
        Assert.Equal([false, true, true], [table.IsNumeric(0), table.IsNumeric(1), table.IsNumeric(2)]);
        Assert.Equal("$12", table.Figures[0].Value);
    }

    [Fact]
    public void A_table_takes_numbers_and_gaps_and_pads_a_short_row()
    {
        var table = Read("root = Table(\"T\", [\"a\", \"b\", \"c\"], [[\"x\", 2026, \"\"], [\"y\"]])");

        Assert.Equal(["x", "2026", ""], table.TableRows[0]);
        Assert.Equal(["y", "", ""], table.TableRows[1]);
    }

    [Theory]
    [InlineData("root = Table(\"T\", [], [[\"x\"]])")]
    [InlineData("root = Table(\"T\", [\"a\"], [])")]
    [InlineData("root = Table(\"T\", [\"a\"], [[\"x\", \"lost\"]])")]
    [InlineData("root = Table(\"T\", [\"a\"], [\"x\"])")]
    public void A_table_that_would_lose_something_is_not_a_table(string source) => Assert.Null(ChartReader.Read(source));

    [Fact]
    public void A_long_table_shows_its_first_rows_and_says_so()
    {
        var table = Read($"root = Table(\"T\", [\"a\"], [{string.Join(", ", Enumerable.Repeat("[\"x\"]", 201))}])");

        Assert.Equal(200, table.TableRows.Count);
        Assert.Equal(ChartText.TooManyRows, table.Problem);
    }

    [Fact]
    public void A_web_reply_shows_a_table_that_copies_safely()
    {
        const string Source = "root = Table(\"T\", [\"Name\", \"Change\"], [[\"=1+1\", \"-$5\"], [\"<b>\", \"+2%\"]])";

        Assert.Equal("Name\tChange\n'=1+1\t-$5\n<b>\t+2%\n", Read(Source).ToTabText());
        var html = ChartHtml.Card(Source);
        Assert.NotNull(html);
        Assert.Contains("&lt;b&gt;", html, StringComparison.Ordinal);
        Assert.Contains("<th class=\"num\">Change</th>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Show table", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Figures_can_stand_alone()
    {
        var chart = Read("root = Figures(\"Today\", [f])\nf = Figure(\"Open\", \"3\")");

        Assert.Equal(ChartKind.Figures, chart.Kind);
        Assert.Equal("Open\t3\n", chart.ToTabText());
    }

    [Fact]
    public void Copied_words_cannot_become_formulas()
    {
        var chart = Read("root = BarChart(\"T\", [\"=1+1\"], [a])\na = Series(\"@x\", [-5])");

        Assert.Equal("\t'@x\n'=1+1\t-5\n", chart.ToTabText());
    }

    [Theory]
    [InlineData("$", -1500, "-$1,500", "-$1.5K")]
    [InlineData("%", 12.5, "12.5%", "12.5%")]
    [InlineData("ms", 2_000_000, "2,000,000 ms", "2M")]
    public void Numbers_carry_their_unit(string unit, double value, string cell, string axis)
    {
        var chart = new ReplyChart { Kind = ChartKind.Columns, Title = "T", Unit = unit };

        Assert.Equal(cell, chart.Format(value));
        Assert.Equal(axis, chart.AxisLabel(value));
    }

    [Theory]
    [InlineData("BarChart", "[5, -3]")]
    [InlineData("LineChart", "[0, 0]")]
    public void The_picture_carries_the_labels_and_no_markup_of_the_models(string kind, string values)
    {
        var chart = Read($"root = {kind}(\"T\", [\"<i>\", \"b\"], [a])\na = Series(\"A\", {values})");

        var svg = ChartModel.Svg(chart, dark: true);

        Assert.Contains("<svg", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("<i>", svg, StringComparison.Ordinal);
        Assert.Contains("&lt;i", svg, StringComparison.Ordinal);
    }
}
