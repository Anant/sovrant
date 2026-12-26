using System.Globalization;
using System.Text;
using global::DocumentFormat.OpenXml;
using global::DocumentFormat.OpenXml.Packaging;
using Sovrant.Runtime.Library;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using A = global::DocumentFormat.OpenXml.Drawing;
using S = global::DocumentFormat.OpenXml.Spreadsheet;
using W = global::DocumentFormat.OpenXml.Wordprocessing;

namespace Sovrant.Runtime.Documents.Library;

/// <summary>Phase 169 - the text of PDF (PdfPig) and Word, PowerPoint and Excel files (Open XML SDK).</summary>
public sealed class OfficeTextExtractor : ILibraryTextExtractor
{
    private const int MaxPages = 2_000;

    // An Office file is a zip; refuse one that unpacks to far more than a real document would.
    private const long MaxUnpacked = 200L * 1024 * 1024;

    public IReadOnlyCollection<string> Extensions { get; } = [".pdf", ".docx", ".pptx", ".xlsx"];

    public ExtractedText Extract(string fileName, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var extension = Path.GetExtension(fileName).ToUpperInvariant();
        try
        {
            if (extension == ".PDF")
                return Pdf(content);

            CheckUnpackedSize(fileName, content);
            using var stream = new MemoryStream(content, writable: false);
            return extension switch
            {
                ".DOCX" => Word(stream),
                ".PPTX" => PowerPoint(stream),
                _ => Excel(stream),
            };
        }
#pragma warning disable CA1031 // the parsers throw many types for a damaged or protected file
        catch (Exception ex) when (ex is not (LibraryException or OutOfMemoryException or OperationCanceledException))
#pragma warning restore CA1031
        {
            throw new LibraryException($"{fileName} couldn't be read. It may be damaged or password protected.", ex);
        }
    }

    private static void CheckUnpackedSize(string fileName, byte[] content)
    {
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(content, writable: false));
        if (zip.Entries.Sum(e => e.Length) > MaxUnpacked)
            throw new LibraryException($"{fileName} unpacks to too much to read.");
    }

    private static ExtractedText Pdf(byte[] content)
    {
        using var pdf = PdfDocument.Open(content);
        var sections = new List<LibrarySection>();
        var total = 0;
        for (var i = 1; i <= Math.Min(pdf.NumberOfPages, MaxPages) && total <= LibraryLimit; i++)
        {
            var text = ContentOrderTextExtractor.GetText(pdf.GetPage(i));
            total += text.Length;
            sections.Add(new LibrarySection($"page {i}", text));
        }
        return new ExtractedText(sections, pdf.NumberOfPages);
    }

    // Past the Library's own limit, so it can say the file holds too much, without reading all of it.
    private const int LibraryLimit = 2_100_000;

    private static ExtractedText Word(Stream stream)
    {
        using var doc = WordprocessingDocument.Open(stream, false);
        var body = doc.MainDocumentPart?.Document?.Body;
        var text = new StringBuilder();
        foreach (var paragraph in body?.Descendants<W.Paragraph>() ?? [])
        {
            text.AppendLine(paragraph.InnerText);
            if (text.Length > LibraryLimit) break;
        }
        return new ExtractedText([new LibrarySection(string.Empty, text.ToString())], null);
    }

    private static ExtractedText PowerPoint(Stream stream)
    {
        using var deck = PresentationDocument.Open(stream, false);
        var part = deck.PresentationPart;
        var sections = new List<LibrarySection>();
        var number = 0;
        foreach (var id in part?.Presentation?.SlideIdList?.Elements<global::DocumentFormat.OpenXml.Presentation.SlideId>() ?? [])
        {
            number++;
            if (id.RelationshipId?.Value is not { } relationship || part!.GetPartById(relationship) is not SlidePart slide)
                continue;
            var text = string.Join('\n', slide.Slide?.Descendants<A.Paragraph>().Select(p => p.InnerText) ?? []);
            sections.Add(new LibrarySection($"slide {number}", text));
        }
        return new ExtractedText(sections, number);
    }

    private static ExtractedText Excel(Stream stream)
    {
        using var book = SpreadsheetDocument.Open(stream, false);
        var part = book.WorkbookPart;
        var shared = part?.SharedStringTablePart?.SharedStringTable?.Elements<S.SharedStringItem>().Select(i => i.InnerText).ToList() ?? [];
        var sections = new List<LibrarySection>();
        var total = 0;
        foreach (var sheet in part?.Workbook?.Sheets?.Elements<S.Sheet>() ?? [])
        {
            if (sheet.Id?.Value is not { } id || part!.GetPartById(id) is not WorksheetPart worksheet)
                continue;
            var text = new StringBuilder();
            foreach (var row in worksheet.Worksheet?.Descendants<S.Row>() ?? [])
            {
                var cells = row.Elements<S.Cell>().Select(c => CellText(c, shared)).Where(v => v.Length > 0);
                var line = string.Join(" | ", cells);
                if (line.Length > 0) text.AppendLine(line);
                if (total + text.Length > LibraryLimit) break;
            }
            total += text.Length;
            sections.Add(new LibrarySection($"sheet {sheet.Name?.Value}", text.ToString()));
        }
        return new ExtractedText(sections, null);
    }

    private static string CellText(S.Cell cell, List<string> shared)
    {
        if (cell.DataType?.Value == S.CellValues.SharedString)
        {
            return int.TryParse(cell.CellValue?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var at) && at >= 0 && at < shared.Count
                ? shared[at]
                : string.Empty;
        }
        return cell.DataType?.Value == S.CellValues.InlineString ? cell.InlineString?.InnerText ?? string.Empty : cell.CellValue?.Text ?? string.Empty;
    }
}
