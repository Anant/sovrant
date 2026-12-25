using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Mermaider;
using Mermaider.Models;

namespace Sovrant.Rendering;

/// <summary>Draws <c>mermaid</c> source the same way in both apps, without a browser or scripts.</summary>
public static partial class DiagramDrawer
{
    private const int MostDescribed = 30;

    // A reply's diagram is drawn while the person waits, so give up on one far past what anyone could read.
    private static readonly ResourceLimits s_limits = new()
    {
        MaxInputLength = 50_000,
        MaxElements = 1_000,
        MaxOutputLength = 2_000_000,
        RenderDeadline = TimeSpan.FromSeconds(2),
    };

    public static bool IsDiagram(string? language) =>
        string.Equals(language, "mermaid", StringComparison.OrdinalIgnoreCase);

    /// <summary>Draws source that a model wrote. Its own colours are left out, so that text stays readable in both themes.</summary>
    public static Diagram Draw(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var readable = WithoutClicks(source);
        return Draw(_ => readable, new StrictStylingOptions(), Describe);
    }

    /// <param name="sourceFor">The source for one theme.</param>
    /// <param name="styling">Set for source whose own colours must be left out.</param>
    /// <param name="describe">Puts the drawing into words, from its source and its SVG.</param>
    internal static Diagram Draw(
        Func<DiagramColors, string> sourceFor, StrictStylingOptions? styling, Func<string, XElement, string> describe)
    {
        try
        {
            var lightSource = sourceFor(DiagramColors.Light);
            var light = Render(lightSource, DiagramColors.Light, styling);
            var dark = Render(sourceFor(DiagramColors.Dark), DiagramColors.Dark, styling);

            var root = XElement.Parse(light);
            if (!root.Descendants().Any(e => e.Name.LocalName == "text"))
                return Failed("This diagram is empty", "It has nothing in it.");

            return new Diagram
            {
                LightSvg = light,
                DarkSvg = dark,
                Width = Length(root, "width"),
                Height = Length(root, "height"),
                Description = describe(lightSource, root),
            };
        }
        catch (Exception ex) when (ex is MermaidResourceLimitException or OperationCanceledException)
        {
            return Failed("This diagram is too large to draw", "It is too large. Please make it smaller or split it.");
        }
        catch (MermaidParseException ex)
        {
            return ex.Line is { } line
                ? Failed($"This diagram has a mistake on line {line.ToString(CultureInfo.InvariantCulture)}", $"Line {line.ToString(CultureInfo.InvariantCulture)}: {ex.Problem ?? ex.Message}")
                : Failed("This diagram isn't one Sovrant can read", ex.Message);
        }
#pragma warning disable CA1031 // The library reads text a model wrote: whatever goes wrong, the reply still has to be shown.
        catch (Exception)
#pragma warning restore CA1031
        {
            return Failed("This diagram couldn't be drawn", "It couldn't be drawn.");
        }
    }

    private static Diagram Failed(string what, string detail) => new()
    {
        Problem = $"{what}, so its source is shown instead.",
        FixRequest = $"The diagram you drew can't be shown. {detail.TrimEnd('.')}. Please correct it and send the whole diagram again.",
    };

    private static string Render(string source, DiagramColors colors, StrictStylingOptions? styling)
    {
        var svg = MermaidRenderer.RenderSvg(source, new RenderOptions
        {
            // Neither an image in a page nor Skia reads CSS variables.
            ResolveColors = true,
            Bg = colors.Background,
            Fg = colors.Text,
            Accent = colors.Accent,
            Border = colors.Border,
            Surface = colors.Surface,
            Line = colors.Line,
            Font = "Inter",
            MonoFont = "Inter",
            Style = DiagramStyle.Blueprint,
            Elevation = 0,
            Gradient = false,
            Strict = styling,
            Limits = s_limits,
        });
        return svg == MermaidRenderer.FallbackSvg ? throw new InvalidOperationException("The drawing was not valid SVG.") : svg;
    }

    private static double Length(XElement root, string name) =>
        double.TryParse(root.Attribute(name)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var length) ? length : 0;

    // An image can't be clicked, and the library doesn't know these lines. A comment keeps the line numbers right.
    private static string WithoutClicks(string source) => ClickLine().Replace(source, "%%");

    [GeneratedRegex(@"^[ \t]*click[ \t]+[\w-]+[ \t]+(?:href\b|call\b|""|\w+\s*$|\w+[ \t]*\(|\w+[ \t]+"").*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ClickLine();

    private static string Describe(string source, XElement svg)
    {
        if (Written(source) is { } written) return written;

        var arrows = Arrows(source);
        if (arrows.Count > 0) return $"Diagram. {Join(arrows, ". ")}.";

        var words = svg.Descendants().Where(e => e.Name.LocalName == "text")
            .Select(TextOf).Where(text => text.Length > 0).ToList();
        return $"Diagram with: {Join(words, ", ")}.";
    }

    private static string? Written(string source)
    {
        var title = AccessibleTitle().Match(source).Groups["text"].Value.Trim();
        var description = AccessibleDescription().Match(source).Groups["text"].Value.Trim();
        return (title, description) switch
        {
            ({ Length: 0 }, { Length: 0 }) => null,
            (_, { Length: 0 }) => title,
            ({ Length: 0 }, _) => description,
            _ => $"{title}. {description}",
        };
    }

    [GeneratedRegex(@"^[ \t]*accTitle[ \t]*:(?<text>[^\r\n]*)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex AccessibleTitle();

    [GeneratedRegex(@"^[ \t]*accDescr[ \t]*(?::(?<text>[^\r\n]*)|\{(?<text>[^}]*)\})", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex AccessibleDescription();

    private static List<string> Arrows(string source)
    {
        MermaidGraph graph;
        try
        {
            graph = MermaidRenderer.Parse(source, ParseMode.Strict);
        }
#pragma warning disable CA1031 // Only some kinds of diagram are made of boxes and arrows; the others are described by their words.
        catch (Exception)
#pragma warning restore CA1031
        {
            return [];
        }

        string Name(string id) => graph.Nodes.TryGetValue(id, out var node) && Plain(node.Label) is { Length: > 0 } label ? label : id;
        return [.. graph.Edges.Select(edge => Plain(edge.Label) is { Length: > 0 } label
            ? $"{Name(edge.Source)} to {Name(edge.Target)}: {label}"
            : $"{Name(edge.Source)} to {Name(edge.Target)}")];
    }

    private static string Join(List<string> parts, string separator) =>
        parts.Count <= MostDescribed
            ? string.Join(separator, parts)
            : $"{string.Join(separator, parts.Take(MostDescribed))}{separator}and {parts.Count - MostDescribed} more";

    private static string TextOf(XElement text)
    {
        var lines = text.Elements().ToList();
        return Plain(lines.Count == 0 ? text.Value : string.Join(' ', lines.Select(line => line.Value)));
    }

    private static string Plain(string? label) =>
        label is null ? string.Empty : Spaces().Replace(Tags().Replace(label, " "), " ").Trim();

    [GeneratedRegex(@"<[^<>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>Text as a quoted label, broken into lines, with nothing in it read as markup.</summary>
    internal static string Label(string text, int lineLength, int mostLines)
    {
        var words = Spaces().Replace(text, " ").Trim().Split(' ');
        var lines = new List<string>();
        var line = new StringBuilder();
        foreach (var word in words)
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > lineLength)
            {
                lines.Add(line.ToString());
                line.Clear();
            }
            if (line.Length > 0) line.Append(' ');
            line.Append(word.Length > lineLength ? string.Concat(word.AsSpan(0, lineLength - 1), "…") : word);
        }
        lines.Add(line.ToString());
        if (lines.Count > mostLines)
        {
            lines.RemoveRange(mostLines, lines.Count - mostLines);
            lines[^1] = lines[^1].TrimEnd('.', ',', ' ') + "…";
        }
        return string.Join("<br/>", lines.Select(Escape));
    }

    private static string Escape(string text)
    {
        var builder = new StringBuilder(text.Length + 16);
        foreach (var c in text)
        {
            // The library turns a written-out < back into the start of a tag, so angle quotes stand in for it.
            if (c == '<') builder.Append('‹');
            else if (c == '>') builder.Append('›');
            else if (c is '"' or '#' or '*' or '_' or '`' or '~' or '&' or '\\' or ';' or '|')
                builder.Append(CultureInfo.InvariantCulture, $"#{(int)c};");
            else builder.Append(c);
        }
        return builder.ToString();
    }
}
