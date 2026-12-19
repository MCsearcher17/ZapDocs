using DocumentFormat.OpenXml.Packaging;
using ZapDocs.Converters.PdfStyle;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace ZapDocs.Tests;

/// <summary>
/// Word's PDF reflow drops page breaks, so a PDF page that ends early pulls the next page up. The restorer puts a
/// "page break before" on every paragraph that starts a PDF page, and none inside a paragraph that runs on.
/// </summary>
public class RestorerPageBreakTests
{
    private static readonly PdfTextStyle Body = new("Times New Roman", 11, false, false);

    private static readonly (string Text, int[] Pages)[] Paragraphs =
    [
        ("Introduction section text ends early on the first page.", [1]),
        ("Methods heading starts the second page of the report.", [2]),
        ("This long paragraph begins on page two and continues onto page three without a break.", [2, 3]),
        ("Results paragraph follows on the third page.", [3]),
        ("Appendix material opens the fourth page here.", [4]),
    ];

    private static PdfStyleMap Map()
    {
        var glyphs = new List<PdfStyledGlyph>();
        foreach (var (text, pages) in Paragraphs)
        {
            var x = 72.0;
            var gap = false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == ' ')
                {
                    gap = true;
                    x += 3;
                    continue;
                }

                // A paragraph on two pages: its second half is on the later page.
                var page = pages.Length == 1 || i < text.Length / 2 ? pages[0] : pages[^1];
                glyphs.Add(new PdfStyledGlyph(c.ToString(), Body, page, x, 700, 5, gap, i == 0, 0));
                x += 5;
                gap = false;
            }
        }

        return new PdfStyleMap(glyphs, 4);
    }

    private static string WriteDocx(TempDir dir)
    {
        var path = dir.Combine("reflow.docx");
        using (var doc = WordprocessingDocument.Create(path, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new W.Body();
            foreach (var (text, _) in Paragraphs)
                body.Append(new W.Paragraph(new W.Run(new W.Text(text) { Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve })));

            // Word kept the last page break itself.
            var last = body.Elements<W.Paragraph>().Last();
            last.PrependChild(new W.Run(new W.Break { Type = W.BreakValues.Page }));
            body.Append(new W.SectionProperties());
            main.Document = new W.Document(body);
            main.Document.Save();
        }

        return path;
    }

    [Fact]
    public void Paragraphs_that_start_a_pdf_page_get_a_page_break_again()
    {
        using var dir = new TempDir();
        var path = WriteDocx(dir);

        var report = DocxStyleRestorer.Restore(path, Map(), CancellationToken.None);
        Assert.True(report.MatchRatio > 0.9, $"match ratio {report.MatchRatio}");

        using var doc = WordprocessingDocument.Open(path, false);
        var paragraphs = doc.MainDocumentPart!.Document.Body!.Elements<W.Paragraph>().ToList();
        bool BreakBefore(int i) => paragraphs[i].ParagraphProperties?.PageBreakBefore is not null;

        Assert.False(BreakBefore(0));
        Assert.True(BreakBefore(1), "the paragraph that opens page 2 must start a new page");
        Assert.False(BreakBefore(2), "page 2 continues: no break");
        Assert.False(BreakBefore(3), "the paragraph that runs on from page 2 carries page 3: no break");
        Assert.False(BreakBefore(4), "Word's own page break is kept and not doubled");
        Assert.Single(paragraphs[4].Descendants<W.Break>());

        var errors = new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(doc).ToList();
        Assert.Empty(errors);
    }
}
