using Markdig;
using Markdig.Syntax;

namespace Sovrant.Rendering;

/// <summary>
/// Reads a reply's markdown the same way in both apps. Each app draws the result with its own controls.
/// </summary>
public static class ReplyMarkdown
{
    private static readonly MarkdownPipeline s_pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .MakeSafe()
        .Build();

    /// <summary>Redraw an arriving reply at most this often.</summary>
    public static TimeSpan RedrawInterval { get; } = TimeSpan.FromMilliseconds(100);

    /// <summary>The settings <see cref="Parse"/> uses, for a renderer that needs them.</summary>
    public static MarkdownPipeline Pipeline => s_pipeline;

    /// <param name="text">The reply so far.</param>
    /// <param name="arriving">True while more text is expected: marks that are only half written are hidden.</param>
    public static MarkdownDocument Parse(string text, bool arriving) => Parse(text, arriving, out _);

    /// <param name="text">The reply so far.</param>
    /// <param name="arriving">True while more text is expected: marks that are only half written are hidden.</param>
    /// <param name="source">The text that was read; the positions in the document refer to it.</param>
    public static MarkdownDocument Parse(string text, bool arriving, out string source)
    {
        ArgumentNullException.ThrowIfNull(text);
        source = arriving ? UnfinishedMarkdown.Tidy(text) : text;
        return Markdown.Parse(source, s_pipeline);
    }

    /// <summary>True for a code block whose closing fence has not arrived yet.</summary>
    public static bool IsBeingWritten(CodeBlock code, bool arriving) =>
        arriving && code is FencedCodeBlock { ClosingFencedCharCount: 0 };

    /// <summary>The code without the line break after its last line.</summary>
    public static string CodeOf(LeafBlock code)
    {
        ArgumentNullException.ThrowIfNull(code);
        return code.Lines.ToString().TrimEnd('\r', '\n');
    }

    /// <summary>The language named after the opening fence, or null.</summary>
    public static string? LanguageOf(CodeBlock code) =>
        code is FencedCodeBlock { Info: { Length: > 0 } info } ? info : null;
}
