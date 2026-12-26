namespace Sovrant.Runtime.Library;

/// <summary>The text of a file, in sections, and its page or slide count when it has one.</summary>
public sealed record ExtractedText(IReadOnlyList<LibrarySection> Sections, int? PageCount);

/// <summary>Takes the text out of one family of file types.</summary>
public interface ILibraryTextExtractor
{
    /// <summary>The extensions it reads, each with its dot, such as ".pdf".</summary>
    IReadOnlyCollection<string> Extensions { get; }

    /// <summary>Throws <see cref="LibraryException"/> when the file is damaged or protected.</summary>
    ExtractedText Extract(string fileName, byte[] content);
}

/// <summary>Plain text, Markdown, CSV and the like.</summary>
public sealed class PlainTextExtractor : ILibraryTextExtractor
{
    public IReadOnlyCollection<string> Extensions { get; } = [".txt", ".md", ".markdown", ".csv", ".tsv", ".json", ".yaml", ".yml", ".log"];

    public ExtractedText Extract(string fileName, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var reader = new StreamReader(new MemoryStream(content), detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        if (text.Contains('\0', StringComparison.Ordinal))
            throw new LibraryException($"{fileName} isn't a text file.");
        return new ExtractedText([new LibrarySection(string.Empty, text)], null);
    }
}
