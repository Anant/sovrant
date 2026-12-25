using System.Globalization;
using System.Net.Mail;
using System.Text;

namespace Sovrant.Rendering.Forms;

public enum FormFieldKind
{
    Text,
    Email,
    Number,
    Date,
    Choice,
    Check,
}

/// <param name="Name">The model's name for the field, unique in its form.</param>
/// <param name="Value">What the model filled in; "Yes" or "No" for a tick box.</param>
public sealed record FormField(
    string Name, string Label, FormFieldKind Kind, string Value, bool Required, IReadOnlyList<string> Options);

/// <summary>Where a form in a chat stands.</summary>
public enum FormState
{
    /// <summary>The reply is still arriving: the fields can be read, the buttons are off.</summary>
    Arriving,

    /// <summary>Waiting for the person.</summary>
    Open,

    /// <summary>The next message holds its answers.</summary>
    Sent,

    /// <summary>The chat moved on without them.</summary>
    Passed,
}

/// <summary>
/// A form in a reply (Phase 150). A form sends words and nothing else: its answers go back as an ordinary message,
/// so nothing a model writes here can run a tool or get past an approval.
/// </summary>
public sealed record ReplyForm
{
    public const string Yes = "Yes";
    public const string No = "No";

    private const string LeftEmpty = "(left empty)";
    private const int MaxAnswer = 500;

    public required string Title { get; init; }

    public IReadOnlyList<FormField> Fields { get; init; } = [];

    /// <summary>True when the form asked for a password or a key. It is not shown.</summary>
    public bool AsksForSecrets { get; init; }

    /// <summary>Where each field starts: what the model filled in, or the first choice of a list.</summary>
    public Dictionary<string, string> Defaults() =>
        Fields.ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal);

    /// <summary>What is wrong with an answer, in a sentence; null when it can be sent.</summary>
    public static string? Check(FormField field, string? value)
    {
        ArgumentNullException.ThrowIfNull(field);
        var answer = value?.Trim() ?? string.Empty;
        if (field.Kind == FormFieldKind.Check) return null;
        if (answer.Length == 0) return field.Required ? "Fill this in." : null;
        if (answer.Length > MaxAnswer) return $"Keep this under {MaxAnswer} characters.";
        return field.Kind switch
        {
            FormFieldKind.Email when !IsEmail(answer) => "Enter a full email address, like finance@example.com.",
            FormFieldKind.Number when !double.TryParse(answer, NumberStyles.Float, CultureInfo.InvariantCulture, out _) =>
                "Enter a number, like 250 or 12.5.",
            FormFieldKind.Date when !DateOnly.TryParseExact(answer, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) =>
                "Enter a date as year-month-day, like 2026-03-31.",
            FormFieldKind.Choice when !field.Options.Contains(answer, StringComparer.Ordinal) => "Pick one from the list.",
            _ => null,
        };
    }

    public bool CanSend(IReadOnlyDictionary<string, string> values) =>
        !AsksForSecrets && Fields.All(f => Check(f, values.GetValueOrDefault(f.Name)) is null);

    /// <summary>The message the answers are sent as.</summary>
    public string Message(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var text = new StringBuilder(Title).Append(':');
        foreach (var field in Fields)
        {
            var answer = (values.GetValueOrDefault(field.Name) ?? string.Empty).ReplaceLineEndings(" ").Trim();
            if (field.Kind == FormFieldKind.Check) answer = answer == Yes ? Yes : No;
            text.Append("\n- ").Append(field.Label).Append(": ").Append(answer.Length == 0 ? LeftEmpty : answer);
        }
        return text.ToString();
    }

    /// <summary>The answers in a message <see cref="Message"/> made, by field name; null when it is any other message.</summary>
    public Dictionary<string, string>? Answers(string? message)
    {
        if (AsksForSecrets || message is null) return null;
        var lines = message.ReplaceLineEndings("\n").Split('\n');
        if (lines.Length != Fields.Count + 1 || lines[0] != Title + ":") return null;

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < Fields.Count; i++)
        {
            var start = $"- {Fields[i].Label}: ";
            if (!lines[i + 1].StartsWith(start, StringComparison.Ordinal)) return null;
            var answer = lines[i + 1][start.Length..];
            values[Fields[i].Name] = answer == LeftEmpty ? string.Empty : answer;
        }
        return values;
    }

    public FormState State(bool arriving, string? nextMessage) =>
        arriving ? FormState.Arriving
        : nextMessage is null ? FormState.Open
        : Answers(nextMessage) is not null ? FormState.Sent
        : FormState.Passed;

    private static bool IsEmail(string text) =>
        MailAddress.TryCreate(text, out var address) && address.Address == text && address.Host.Contains('.', StringComparison.Ordinal);
}
