using System.Text.RegularExpressions;
using Markdig.Syntax;
using OpenUI.Lang;
using OpenUI.Lang.Library;
using OpenUI.Lang.Values;
using Sovrant.Rendering.Charts;

namespace Sovrant.Rendering.Forms;

/// <summary>
/// Reads an <c>openui</c> block that holds a form. As with charts, only the components listed here exist. A form that
/// asks for a password or a key is marked so, and neither app shows its fields.
/// </summary>
public static partial class FormReader
{
    public const int MaxFields = 8;
    public const int MaxOptions = 30;

    private const int MaxText = 120;
    private const int MaxSource = 16_000;

    private static readonly OpenUIParser s_parser = new(Library());

    [GeneratedRegex(@"pass[\s_-]?(word|code|phrase)|\bpwd\b|secret|\btoken\b|api[\s_-]?key|access[\s_-]?key|private[\s_-]?key|credential|\bpin\b|\bcvv\b|\bcvc\b|card[\s_-]?number|social security|recovery (code|phrase)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Secret();

    /// <summary>
    /// True when a message holds the answers to a form in the reply before it. The form's card then shows them, so the
    /// apps don't show the same words a second time as a message.
    /// </summary>
    public static bool IsAnswerTo(string reply, string message)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ArgumentNullException.ThrowIfNull(message);
        if (!reply.Contains("root = Form(", StringComparison.Ordinal)) return false;
        return ReplyMarkdown.Parse(reply, arriving: false).OfType<FencedCodeBlock>()
            .Where(code => ChartReader.IsChart(ReplyMarkdown.LanguageOf(code)))
            .Select(code => ReplyMarkdown.CodeOf(code))
            .Any(source => LooksLikeForm(source) && Read(source)?.Answers(message) is not null);
    }

    /// <summary>True for a block that is meant to be a form, whether or not it can be read.</summary>
    public static bool LooksLikeForm(string source) =>
        source is not null && source.TrimStart().StartsWith("root = Form(", StringComparison.Ordinal);

    /// <summary>The form, or null when the block is not one this can show.</summary>
    public static ReplyForm? Read(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length > MaxSource) return null;
        try
        {
            var result = OpenUIEvaluator.Evaluate(s_parser.Parse(source));
            return result.Root is { IsUnknown: false, Type: "Form" } root ? Read(root) : null;
        }
#pragma warning disable CA1031 // whatever a model wrote, the reply must still be shown
        catch (Exception)
        {
            return null;
        }
#pragma warning restore CA1031
    }

    private static ReplyForm? Read(OuiComponent root)
    {
        if (Text(Prop(root, "title")) is not { } title) return null;
        if (!Prop(root, "fields").TryGetArray(out var items) || items.Count is 0 or > MaxFields) return null;

        var fields = new List<FormField>(items.Count);
        var secrets = Secret().IsMatch(title);
        foreach (var item in items)
        {
            if (!item.TryGetComponent(out var component) || Field(component) is not { } field) return null;
            if (fields.Any(f => f.Name == field.Name || f.Label == field.Label)) return null;
            secrets |= Secret().IsMatch(field.Name) || Secret().IsMatch(field.Label);
            fields.Add(field);
        }
        return secrets
            ? new ReplyForm { Title = title, AsksForSecrets = true }
            : new ReplyForm { Title = title, Fields = fields };
    }

    private static FormField? Field(OuiComponent component)
    {
        if (Text(Prop(component, "name")) is not { } name || Text(Prop(component, "label")) is not { } label) return null;
        var required = !(Prop(component, "required").TryGetBoolean(out var needed) && !needed);

        if (component.Type == "CheckField")
        {
            var ticked = Prop(component, "checked").TryGetBoolean(out var on) && on;
            return new FormField(name, label, FormFieldKind.Check, ticked ? ReplyForm.Yes : ReplyForm.No, false, []);
        }

        var value = Text(Prop(component, "value")) ?? Number(Prop(component, "value"));
        if (component.Type == "SelectField")
        {
            if (!Prop(component, "options").TryGetArray(out var list) || list.Count is 0 or > MaxOptions) return null;
            var options = new List<string>(list.Count);
            foreach (var entry in list)
            {
                if ((Text(entry) ?? Number(entry)) is not { } option) return null;
                if (!options.Contains(option, StringComparer.Ordinal)) options.Add(option);
            }
            return new FormField(name, label, FormFieldKind.Choice,
                value is not null && options.Contains(value, StringComparer.Ordinal) ? value : options[0], required, options);
        }

        if (component.Type != "TextField") return null;
        var kind = Text(Prop(component, "type")) switch
        {
            "email" => FormFieldKind.Email,
            "number" => FormFieldKind.Number,
            "date" => FormFieldKind.Date,
            "password" => (FormFieldKind?)null,
            _ => FormFieldKind.Text,
        };
        // A password box is refused by its label too, so the form says why instead of turning into code.
        return kind is null
            ? new FormField(name, "password", FormFieldKind.Text, string.Empty, required, [])
            : new FormField(name, label, kind.Value, value ?? string.Empty, required, []);
    }

    private static OuiValue Prop(OuiComponent component, string name) =>
        component.TryGetProp(name, out var prop) && prop is { Value: var value } ? value : OuiValue.Null;

    private static string? Text(OuiValue value) =>
        value.TryGetString(out var text) && !string.IsNullOrWhiteSpace(text)
            ? (text.Length > MaxText ? text[..MaxText] + "…" : text).ReplaceLineEndings(" ").Trim()
            : null;

    private static string? Number(OuiValue value) =>
        value.TryGetNumber(out var number) ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

    private static OpenUILibrary Library()
    {
        static PropSpec Words(string name, bool required = true) => new(name, TypeShape.String, required);
        static PropSpec Flag(string name) => new(name, TypeShape.Boolean, false);

        return OpenUILibrary.CreateBuilder("sovrant-forms")
            .Root("Form")
            .Add(new ComponentSpec("Form", "Asks for a few details",
                [Words("title"), new PropSpec("fields", new ArrayShape(new ComponentRefShape(["TextField", "SelectField", "CheckField"])), true)]))
            .Add(new ComponentSpec("TextField", "A line of text, an email address, a number or a date",
                [Words("name"), Words("label"), Words("type", false), new PropSpec("value", TypeShape.String, false), Flag("required")]))
            .Add(new ComponentSpec("SelectField", "One choice from a list",
                [Words("name"), Words("label"), new PropSpec("options", new ArrayShape(TypeShape.String), true), Words("value", false), Flag("required")]))
            .Add(new ComponentSpec("CheckField", "A tick box", [Words("name"), Words("label"), Flag("checked")]))
            .Build();
    }
}
