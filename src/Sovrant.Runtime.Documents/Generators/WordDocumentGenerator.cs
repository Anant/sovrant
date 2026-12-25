using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Sovrant.Runtime.Artifacts;

namespace Sovrant.Runtime.Documents.Generators;

/// <summary>
/// Renders the Markdown body into a .docx using the OpenXml SDK.
/// Heading blocks map to Word's built-in Heading 1–6 styles; paragraphs
/// carry inline bold/italic/code; lists become bulleted or numbered
/// runs using the document's default Numbering part.
/// </summary>
public sealed class WordDocumentGenerator : DocumentGeneratorBase
{
    private const string CodeFontFamily = "Consolas";

    public WordDocumentGenerator(IArtifactStore artifactStore) : base(artifactStore) { }

    public override DocumentFormat Format => DocumentFormat.Word;

    protected override string ContentType =>
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    protected override Task<byte[]> RenderAsync(DocumentRequest request, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        using (var wordDoc = WordprocessingDocument.Create(ms, WordprocessingDocumentType.Document, autoSave: true))
        {
            var mainPart = wordDoc.AddMainDocumentPart();
            mainPart.Document = new Document(new Body());
            var body = mainPart.Document.Body!;

            EnsureStyles(mainPart);
            EnsureNumbering(mainPart);

            if (!string.IsNullOrWhiteSpace(request.Title))
                body.AppendChild(BuildHeadingParagraph(request.Title, level: 1));

            foreach (var block in MarkdownModel.Parse(request.Body))
            {
                ct.ThrowIfCancellationRequested();
                AppendBlock(mainPart, body, block);
            }
        }

        return Task.FromResult(ms.ToArray());
    }

    private static void AppendBlock(MainDocumentPart main, Body body, MarkdownBlock block)
    {
        switch (block.Kind)
        {
            case MarkdownBlockKind.Heading:
                var heading = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = $"Heading{block.Level}" }));
                AppendRuns(main, heading, block.Inlines);
                body.AppendChild(heading);
                break;

            case MarkdownBlockKind.Paragraph:
                var para = new Paragraph();
                AppendRuns(main, para, block.Inlines);
                body.AppendChild(para);
                break;

            case MarkdownBlockKind.CodeBlock:
                foreach (var line in (block.RawText ?? string.Empty).Split('\n'))
                {
                    var codePara = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Code" }));
                    var run = new Run(
                        new RunProperties(new RunFonts { Ascii = CodeFontFamily, HighAnsi = CodeFontFamily }),
                        new Text(line) { Space = SpaceProcessingModeValues.Preserve });
                    codePara.AppendChild(run);
                    body.AppendChild(codePara);
                }
                break;

            case MarkdownBlockKind.List:
                if (block.ListItems is null) break;
                foreach (var item in block.ListItems)
                {
                    var listPara = new Paragraph(
                        new ParagraphProperties(
                            new ParagraphStyleId { Val = "ListParagraph" },
                            new NumberingProperties(
                                new NumberingLevelReference { Val = Math.Min(item.Depth, ListLevels - 1) },
                                new NumberingId { Val = item.Ordered ? 2 : 1 })));
                    AppendRuns(main, listPara, item.Runs);
                    body.AppendChild(listPara);
                }
                break;

            case MarkdownBlockKind.Quote:
                var quote = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "IntenseQuote" }));
                AppendRuns(main, quote, block.Inlines);
                body.AppendChild(quote);
                break;

            case MarkdownBlockKind.Table:
                if (block.Rows is not { Count: > 0 } rows) break;
                body.AppendChild(BuildTable(main, rows));
                // Word joins two tables with nothing between them into one.
                body.AppendChild(new Paragraph());
                break;

            case MarkdownBlockKind.ThematicBreak:
                body.AppendChild(new Paragraph(new Run(new Text(new string('—', 40)))));
                break;
        }
    }

    private static Paragraph BuildHeadingParagraph(string text, int level)
    {
        var paragraph = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = $"Heading{level}" }));
        paragraph.AppendChild(new Run(new Text(text)));
        return paragraph;
    }

    private static Table BuildTable(MainDocumentPart main, IReadOnlyList<MarkdownTableRow> rows)
    {
        var columns = Math.Max(1, rows.Max(r => r.Cells.Count));
        var table = new Table(
            new TableProperties(
                new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
                new TableBorders(
                    new TopBorder { Val = BorderValues.Single, Size = 4U },
                    new LeftBorder { Val = BorderValues.Single, Size = 4U },
                    new BottomBorder { Val = BorderValues.Single, Size = 4U },
                    new RightBorder { Val = BorderValues.Single, Size = 4U },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4U },
                    new InsideVerticalBorder { Val = BorderValues.Single, Size = 4U })),
            new TableGrid(Enumerable.Range(0, columns).Select(_ => new GridColumn())));

        foreach (var row in rows)
        {
            var tableRow = new TableRow();
            if (row.IsHeader)
                tableRow.AppendChild(new TableRowProperties(new TableHeader()));

            for (var c = 0; c < columns; c++)
            {
                var paragraph = new Paragraph();
                if (c < row.Cells.Count)
                    AppendRuns(main, paragraph, row.Cells[c], bold: row.IsHeader);

                var cell = new TableCell();
                if (row.IsHeader)
                    cell.AppendChild(new TableCellProperties(new Shading { Val = ShadingPatternValues.Clear, Fill = "D9D9D9" }));
                cell.AppendChild(paragraph);
                tableRow.AppendChild(cell);
            }

            table.AppendChild(tableRow);
        }

        return table;
    }

    private static void AppendRuns(MainDocumentPart main, Paragraph paragraph, IReadOnlyList<MarkdownRun> runs, bool bold = false)
    {
        foreach (var run in runs)
        {
            if (run.Text == "\n")
            {
                paragraph.AppendChild(new Run(new Break()));
                continue;
            }

            var target = MarkdownModel.LinkTarget(run.Url);

            // The order of these properties is fixed by the file format.
            var runProps = new RunProperties();
            if (run.Code)
                runProps.AppendChild(new RunFonts { Ascii = CodeFontFamily, HighAnsi = CodeFontFamily });
            if (run.Bold || bold) runProps.AppendChild(new Bold());
            if (run.Italic) runProps.AppendChild(new Italic());
            if (target is not null)
            {
                runProps.AppendChild(new Color { Val = "0563C1" });
                runProps.AppendChild(new Underline { Val = UnderlineValues.Single });
            }

            var runElement = new Run();
            if (runProps.HasChildren)
                runElement.AppendChild(runProps);

            var lines = run.Text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (i > 0) runElement.AppendChild(new Break());
                runElement.AppendChild(new Text(lines[i]) { Space = SpaceProcessingModeValues.Preserve });
            }

            if (target is null)
                paragraph.AppendChild(runElement);
            else
                paragraph.AppendChild(new Hyperlink(runElement) { Id = main.AddHyperlinkRelationship(target, true).Id });
        }
    }

    private static void EnsureStyles(MainDocumentPart mainPart)
    {
        var stylesPart = mainPart.AddNewPart<StyleDefinitionsPart>();
        var styles = new Styles();
        styles.AppendChild(BuildHeadingStyle(1, 32));
        styles.AppendChild(BuildHeadingStyle(2, 28));
        styles.AppendChild(BuildHeadingStyle(3, 24));
        styles.AppendChild(BuildHeadingStyle(4, 22));
        styles.AppendChild(BuildHeadingStyle(5, 20));
        styles.AppendChild(BuildHeadingStyle(6, 20));
        styles.AppendChild(new Style(
            new StyleName { Val = "Code" },
            new BasedOn { Val = "Normal" },
            new StyleRunProperties(new RunFonts { Ascii = CodeFontFamily, HighAnsi = CodeFontFamily }, new FontSize { Val = "18" }))
        {
            Type = StyleValues.Paragraph,
            StyleId = "Code",
        });
        styles.AppendChild(new Style(
            new StyleName { Val = "List Paragraph" },
            new BasedOn { Val = "Normal" })
        {
            Type = StyleValues.Paragraph,
            StyleId = "ListParagraph",
        });
        stylesPart.Styles = styles;
        stylesPart.Styles.Save();
    }

    private static Style BuildHeadingStyle(int level, int halfPointSize) => new(
        new StyleName { Val = $"Heading {level}" },
        new BasedOn { Val = "Normal" },
        new NextParagraphStyle { Val = "Normal" },
        new StyleRunProperties(new Bold(), new FontSize { Val = halfPointSize.ToString(System.Globalization.CultureInfo.InvariantCulture) }))
    {
        Type = StyleValues.Paragraph,
        StyleId = $"Heading{level}",
    };

    private const int ListLevels = 9;

    private static AbstractNum BuildList(int id, NumberFormatValues format, Func<int, string> text)
    {
        var list = new AbstractNum { AbstractNumberId = id };
        for (var level = 0; level < ListLevels; level++)
        {
            list.AppendChild(new Level(
                new StartNumberingValue { Val = 1 },
                new NumberingFormat { Val = format },
                new LevelText { Val = text(level) },
                new PreviousParagraphProperties(new Indentation
                {
                    Left = (720 * (level + 1)).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Hanging = "360",
                }))
            { LevelIndex = level });
        }
        return list;
    }

    private static void EnsureNumbering(MainDocumentPart mainPart)
    {
        var numberingPart = mainPart.AddNewPart<NumberingDefinitionsPart>();
        var numbering = new Numbering();

        numbering.AppendChild(BuildList(1, NumberFormatValues.Bullet, _ => "•"));
        numbering.AppendChild(BuildList(2, NumberFormatValues.Decimal, level => $"%{level + 1}."));

        numbering.AppendChild(new NumberingInstance(new AbstractNumId { Val = 1 }) { NumberID = 1 });
        numbering.AppendChild(new NumberingInstance(new AbstractNumId { Val = 2 }) { NumberID = 2 });

        numberingPart.Numbering = numbering;
        numberingPart.Numbering.Save();
    }
}
