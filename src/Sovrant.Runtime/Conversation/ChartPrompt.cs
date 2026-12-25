namespace Sovrant.Runtime.Conversation;

/// <summary>
/// Phase 150: what the model is told when the chat it answers in can draw charts. The names are OpenUI Lang's, and
/// <c>Sovrant.Rendering</c> reads exactly these.
/// </summary>
public static class ChartPrompt
{
    /// <summary>A block as the model should write it.</summary>
    public const string Example =
        """
        root = BarChart("Monthly revenue", ["Jul", "Aug"], [a, b], [f1, f2], "$")
        a = Series("Current pricing", [12400, 13100])
        b = Series("Usage-based", [11800, 13900])
        f1 = Figure("Usage-based, 2 months", "$25,700")
        f2 = Figure("Difference", "+1%")
        """;

    /// <summary>A table block as the model should write it.</summary>
    public const string TableExample =
        """
        root = Table("Plans compared", ["Plan", "Price a month", "Seats"], [["Free", "$0", "1"], ["Team", "$12", "25"]], [f1])
        f1 = Figure("Cheapest paid plan", "$12")
        """;

    public const string Text =
        "\n\n## Charts and tables\n" +
        "This chat can draw charts and tables. When numbers are easier to compare as a picture (a trend, or a few things side by side), " +
        "write a fenced code block with the language openui, after a sentence that says what it shows. " +
        "Use a markdown table for small tables of words, and never invent numbers. A chart belongs in the reply, not in an artifact.\n\n" +
        "```openui\n" + Example + "\n```\n\n" +
        "- root is BarChart or LineChart: (title, labels, series, figures, unit). figures and unit are optional.\n" +
        "- Series(name, values): one number for each label. At most 3 series and 24 labels; one unit for the whole chart.\n" +
        "- Figure(label, value): a headline total or change shown above the chart, at most 4. Work them out from the same numbers.\n" +
        "- unit is \"$\", \"%\" or a short word such as \"ms\".\n" +
        "- For headline numbers without a chart: root = Figures(\"Title\", [f1, f2]).\n" +
        "- Write numbers plainly (12400, not 12,400). Use only these components.\n\n" +
        "For a table the person may want to copy into a spreadsheet, or one with headline figures:\n\n" +
        "```openui\n" + TableExample + "\n```\n\n" +
        "- Table(title, columns, rows, figures): each row is a list with one quoted cell per column, written as it should be shown. " +
        "figures is optional. At most 12 columns and 200 rows.";
}
