namespace Sovrant.Rendering;

/// <summary>
/// A diagram drawn for both themes, or the reason it can't be drawn. Show the drawings as images: never put their
/// markup into a page, because a model wrote what they were made from.
/// </summary>
public sealed record Diagram
{
    /// <summary>The drawing for the light theme, as SVG; null when it can't be drawn.</summary>
    public string? LightSvg { get; init; }

    /// <summary>The drawing for the dark theme, as SVG; null when it can't be drawn.</summary>
    public string? DarkSvg { get; init; }

    public double Width { get; init; }

    public double Height { get; init; }

    /// <summary>The drawing in words, for a screen reader.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>One sentence for the person saying why the source is shown instead; null when it is drawn.</summary>
    public string? Problem { get; init; }

    /// <summary>The message <em>Ask for a fix</em> sends; null when it is drawn.</summary>
    public string? FixRequest { get; init; }
}
