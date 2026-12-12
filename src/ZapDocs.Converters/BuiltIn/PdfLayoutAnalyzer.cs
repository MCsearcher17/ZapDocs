using UglyToad.PdfPig.Content;
using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>
/// Turns the styled glyphs of one PDF page (from <see cref="PdfStyleExtractor"/>) into the neutral
/// <see cref="PdfPageModel"/>: lines, blocks (XY-cut), paragraphs, plus the page images read with PdfPig.
/// </summary>
internal static class PdfLayoutAnalyzer
{
    /// <summary>Analyses a page from its glyphs (reading order) and its PdfPig page (size and images).</summary>
    public static PdfPageModel Analyze(Page page, IReadOnlyList<PdfStyledGlyph> glyphs, PdfTextStyle body)
    {
        var model = new PdfPageModel(page.Width, page.Height);

        if (glyphs.Count > 0)
        {
            var lines = PdfLineBuilder.Build(glyphs);
            foreach (var block in PdfBlockSegmenter.Segment(lines))
                PdfParagraphBuilder.Build(block, page.Width, body, model.Paragraphs);
        }

        model.Images.AddRange(PdfImageExtractor.Extract(page));
        return model;
    }
}
