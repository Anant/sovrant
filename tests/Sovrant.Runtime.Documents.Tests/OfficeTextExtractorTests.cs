using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Sovrant.Runtime.Artifacts;
using Sovrant.Runtime.Documents.Generators;
using Sovrant.Runtime.Documents.Library;
using Sovrant.Runtime.Library;

namespace Sovrant.Runtime.Documents.Tests;

/// <summary>Phase 169 - reading back the files Sovrant's own generators write.</summary>
public sealed class OfficeTextExtractorTests
{
    private const string Body = "# Pricing rules\n\nDiscounts start at 250 seats.\n";

    public static TheoryData<string> Kinds => new() { ".docx", ".pptx", ".xlsx", ".pdf" };

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Text_comes_back_out(string extension)
    {
        var root = Directory.CreateTempSubdirectory("sovrant-extract-").FullName;
        var store = new LocalArtifactStore(NullLogger<LocalArtifactStore>.Instance, root);
        try
        {
            IDocumentGenerator generator = extension switch
            {
                ".docx" => new WordDocumentGenerator(store),
                ".pptx" => new PowerPointGenerator(store),
                ".xlsx" => new ExcelDocumentGenerator(store),
                _ => new MigraDocGenerator(store),
            };
            var result = await generator.GenerateAsync(new DocumentRequest
            {
                Format = generator.Format,
                Body = extension == ".xlsx" ? """{"headers":["Rule"],"rows":[["Discounts start at 250 seats."]]}""" : Body,
                FileName = "rules" + extension,
                Scope = new ArtifactScope { WorkspaceId = "ws", ProjectId = "p", RunId = "r" },
            });
            using var copy = new MemoryStream();
            await using (var stream = await store.ReadAsync(result.Handle, result.RelativePath))
                await stream.CopyToAsync(copy);

            var text = new OfficeTextExtractor().Extract("rules" + extension, copy.ToArray());

            Assert.Contains("250", string.Join(' ', text.Sections.Select(s => s.Text)), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_damaged_file_says_so() =>
        Assert.Throws<LibraryException>(() => new OfficeTextExtractor().Extract("x.pdf", Encoding.ASCII.GetBytes("not a pdf")));
}
