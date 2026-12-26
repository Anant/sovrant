using System.Text;

namespace Sovrant.Runtime.Library;

/// <summary>Cuts text into passages small enough to search and quote, breaking between paragraphs or lines.</summary>
public static class LibraryChunker
{
    public const int MaxChunk = 1500;

    public static IEnumerable<LibrarySection> Split(IEnumerable<LibrarySection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        foreach (var section in sections)
        {
            var chunk = new StringBuilder();
            foreach (var line in section.Text.ReplaceLineEndings("\n").Split('\n'))
            {
                if (chunk.Length + line.Length + 1 > MaxChunk && chunk.Length > 0)
                {
                    if (!string.IsNullOrWhiteSpace(chunk.ToString()))
                        yield return section with { Text = chunk.ToString().Trim() };
                    chunk.Clear();
                }

                // A single line longer than a chunk is cut at a space.
                var rest = line;
                while (rest.Length > MaxChunk)
                {
                    var at = rest.AsSpan(0, MaxChunk).LastIndexOf(' ');
                    if (at < MaxChunk / 2) at = MaxChunk;
                    yield return section with { Text = rest[..at].Trim() };
                    rest = rest[at..];
                }
                chunk.Append(rest).Append('\n');
            }
            if (!string.IsNullOrWhiteSpace(chunk.ToString()))
                yield return section with { Text = chunk.ToString().Trim() };
        }
    }
}
