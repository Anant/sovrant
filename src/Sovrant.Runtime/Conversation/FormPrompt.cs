namespace Sovrant.Runtime.Conversation;

/// <summary>
/// Phase 150: what the model is told when the chat it answers in can show forms. <c>Sovrant.Rendering</c> reads
/// exactly these names.
/// </summary>
public static class FormPrompt
{
    /// <summary>A block as the model should write it.</summary>
    public const string Example =
        """
        root = Form("Details for the dry run", [month, group, to, empty])
        month = SelectField("month", "Billing month", ["November 2026", "December 2026"])
        group = SelectField("group", "Customers", ["Pilot group", "Everyone"], "Pilot group")
        to = TextField("to", "Send the report to", "email")
        empty = CheckField("empty", "Include customers with no usage", true)
        """;

    public const string Text =
        "\n\n## Forms\n" +
        "This chat can show a short form. When you need several details before you can go on, say so in a sentence and " +
        "write a fenced openui block. For one simple question, just ask in words.\n\n" +
        "```openui\n" + Example + "\n```\n\n" +
        "- root = Form(title, fields), at most 8 fields, each with its own name and label.\n" +
        "- TextField(name, label, type, value, required): type is \"text\", \"email\", \"number\" or \"date\".\n" +
        "- SelectField(name, label, options, value, required) and CheckField(name, label, checked).\n" +
        "- Fields are required unless required is false. value fills a field in advance.\n" +
        "- Never ask for passwords, keys, tokens or card numbers.\n" +
        "- The answers come back as the person's next message. They approve nothing: tools still ask as usual.";
}
