using System.IO.Compression;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Documents.Generators;
using A = DocumentFormat.OpenXml.Drawing;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Sovrant.Runtime.Documents.Tests;

/// <summary>Tables, nested lists and links reach the finished document.</summary>
public sealed class MarkdownContentTests : IDisposable
{
    private const string Body = """
        # Costs

        | Name | Cost |
        |------|------|
        | **Alpha** | 10 |
        | Beta | 20 |

        ## Steps

        1. first
           - nested detail
        2. second

        > - quoted item

        See [the spec](https://example.com/spec), <https://example.com/auto> and [notes](notes.md) &amp; more.
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "sovrant-md-tests", Guid.NewGuid().ToString("N"));
    private readonly LocalArtifactStore _store;

    public MarkdownContentTests()
    {
        Directory.CreateDirectory(_root);
        _store = new LocalArtifactStore(NullLogger<LocalArtifactStore>.Instance, _root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private async Task<MemoryStream> Generate(IDocumentGenerator generator, string fileName, string body)
    {
        var result = await generator.GenerateAsync(new DocumentRequest
        {
            Format = generator.Format,
            Body = body,
            FileName = fileName,
            Scope = new ArtifactScope { WorkspaceId = "ws", ProjectId = "p", RunId = "r" },
        });
        var copy = new MemoryStream();
        await using var stream = await _store.ReadAsync(result.Handle, result.RelativePath);
        await stream.CopyToAsync(copy);
        copy.Position = 0;
        return copy;
    }

    [Fact]
    public async Task Word_keeps_tables_nested_lists_and_links()
    {
        using var file = await Generate(new WordDocumentGenerator(_store), "a.docx", Body);
        using var doc = WordprocessingDocument.Open(file, false);
        var body = doc.MainDocumentPart!.Document!.Body!;

        var rows = body.Descendants<W.TableRow>().Select(r => r.Descendants<W.TableCell>().Select(c => c.InnerText).ToArray()).ToList();
        Assert.Equal([["Name", "Cost"], ["Alpha", "10"], ["Beta", "20"]], rows);

        var nested = body.Descendants<W.Paragraph>().Single(p => p.InnerText == "nested detail");
        Assert.Equal(1, nested.ParagraphProperties!.NumberingProperties!.NumberingLevelReference!.Val!.Value);
        Assert.Contains("quoted item", body.InnerText, StringComparison.Ordinal);
        Assert.Contains("& more", body.InnerText, StringComparison.Ordinal);
        Assert.DoesNotContain("Markdig", body.InnerText, StringComparison.Ordinal);

        Assert.Equal(
            ["https://example.com/auto", "https://example.com/spec"],
            doc.MainDocumentPart.HyperlinkRelationships.Select(h => h.Uri.ToString()).Order());
        Assert.Empty(new OpenXmlValidator().Validate(doc).Select(e => $"{e.Path?.XPath}: {e.Description}"));
    }

    [Fact]
    public async Task PowerPoint_keeps_tables_nested_lists_and_links()
    {
        using var file = await Generate(new PowerPointGenerator(_store), "a.pptx", Body);
        using var doc = PresentationDocument.Open(file, false);
        var slides = doc.PresentationPart!.SlideParts.ToList();

        var cells = slides.SelectMany(s => s.Slide!.Descendants<A.TableCell>()).Select(c => c.InnerText).Order().ToList();
        Assert.Equal(["10", "20", "Alpha", "Beta", "Cost", "Name"], cells);

        var nested = slides.SelectMany(s => s.Slide!.Descendants<A.Paragraph>()).Single(p => p.InnerText == "nested detail");
        Assert.Equal(1, nested.ParagraphProperties!.Level!.Value);
        Assert.DoesNotContain("Markdig", string.Concat(slides.Select(s => s.Slide!.InnerText)), StringComparison.Ordinal);
        Assert.Equal(2, slides.Sum(s => s.HyperlinkRelationships.Count()));

        var errors = new OpenXmlValidator().Validate(doc)
            .Where(e => e.Part is SlidePart)
            .Select(e => $"{e.Path?.XPath}: {e.Description}");
        Assert.Empty(errors);
    }

    [Fact]
    public async Task PowerPoint_carries_a_long_table_over_slides_with_its_header()
    {
        var table = "| N |\n|---|\n" + string.Join('\n', Enumerable.Range(1, 25).Select(i => $"| {i} |"));

        using var file = await Generate(new PowerPointGenerator(_store), "long.pptx", "# Numbers\n\n" + table);
        using var doc = PresentationDocument.Open(file, false);
        var tables = doc.PresentationPart!.SlideParts.SelectMany(s => s.Slide!.Descendants<A.Table>()).ToList();

        Assert.Equal(3, tables.Count);
        Assert.All(tables, t => Assert.Equal("N", t.Descendants<A.TableRow>().First().InnerText));
        Assert.Equal(28, tables.Sum(t => t.Descendants<A.TableRow>().Count()));
    }

    [Fact]
    public async Task Pdf_takes_nested_lists()
    {
        using var file = await Generate(new MigraDocGenerator(_store), "a.pdf", Body);
        Assert.True(file.Length > 1000);
    }
}
