using DocumentFormat.OpenXml.Packaging;
using ZapDocs.Converters.PdfStyle;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace ZapDocs.Tests;

/// <summary>
/// Word's PDF reflow drops page breaks, so a PDF page that ends early pulls the next page up. The restorer puts a
/// "page break before" on the paragraph after a page that ends early, none after a page that is full down to the
/// bottom (Word paginates that itself) and none inside a paragraph that runs on.
/// </summary>
public class RestorerPageBreakTests
{
    private static readonly PdfTextStyle Body = new("Times New Roman", 11, false, false);

    // Baselines: 700 is high on the page, 100 is the bottom line of a full page, 40 the page number footer.
    private static readonly (string Text, int[] Pages, double[] Baselines)[] Paragraphs =
    [
        ("Introduction section text ends early on the first page.", [1], [700]),
        ("Methods heading starts the second page of the report.", [2], [700]),
        ("This long paragraph begins on page two and continues onto page three without a break.", [2, 3], [100, 700]),
        ("Results paragraph follows on the third page.", [3], [100]),
        ("Appendix material opens the fourth page here.", [4], [100]),
        ("Conclusion starts page five only because page four was full.", [5], [700]),
    ];

    private static PdfStyleMap Map()
    {
        var glyphs = new List<PdfStyledGlyph>();
        foreach (var (text, pages, baselines) in Paragraphs)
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
                var second = pages.Length > 1 && i >= text.Length / 2;
                var page = second ? pages[^1] : pages[0];
                var y = second ? baselines[^1] : baselines[0];
                glyphs.Add(new PdfStyledGlyph(c.ToString(), Body, page, x, y, 5, gap, i == 0, 0));
                x += 5;
                gap = false;
            }
        }

        // Page numbers in the footer of every page must not count as text that reaches the bottom.
        for (var page = 1; page <= 5; page++)
            glyphs.Add(new PdfStyledGlyph(page.ToString(), Body, page, 300, 40, 5, false, true, 0));
        return new PdfStyleMap(glyphs.OrderBy(g => g.Page).ToList(), 5);
    }

    private static string WriteDocx(TempDir dir)
    {
        var path = dir.Combine("reflow.docx");
        using (var doc = WordprocessingDocument.Create(path, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new W.Body();
            foreach (var (text, _, _) in Paragraphs)
                body.Append(new W.Paragraph(new W.Run(new W.Text(text) { Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve })));

            // Word kept the page break before the appendix itself.
            var last = body.Elements<W.Paragraph>().ElementAt(4);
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
        Assert.True(BreakBefore(1), "page 1 ends early: the paragraph that opens page 2 must start a new page");
        Assert.False(BreakBefore(2), "page 2 continues: no break");
        Assert.False(BreakBefore(3), "the paragraph that runs on from page 2 carries page 3: no break");
        Assert.False(BreakBefore(4), "Word's own page break is kept and not doubled");
        Assert.Single(paragraphs[4].Descendants<W.Break>());
        Assert.False(BreakBefore(5), "page 4 is full: Word breaks the page by itself, a hard break could strand a few lines");

        var errors = new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(doc).ToList();
        Assert.Empty(errors);
    }
}
