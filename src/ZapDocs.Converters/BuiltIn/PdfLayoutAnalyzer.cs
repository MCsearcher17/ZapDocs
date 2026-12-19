using UglyToad.PdfPig.Content;
using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>
/// Turns the styled glyphs of one PDF page (from <see cref="PdfStyleExtractor"/>) into the neutral
/// <see cref="PdfPageModel"/>: lines, tables, blocks (XY-cut), paragraphs and images in reading order.
/// </summary>
internal static class PdfLayoutAnalyzer
{
    /// <summary>Images larger than this share of the page (backgrounds, scans) are not placed in the text flow.</summary>
    private const double MaxFlowImageShare = 0.6;

    /// <summary>Analyses a page from its glyphs (reading order) and its PdfPig page (size, rulings and images).</summary>
    public static PdfPageModel Analyze(Page page, IReadOnlyList<PdfStyledGlyph> glyphs, PdfTextStyle body)
    {
        var rulings = glyphs.Count > 0 ? PdfRulings.Extract(page) : [];
        var graphics = glyphs.Count > 0 ? PdfRulings.ExtractGraphics(page) : [];
        return Analyze(page.Width, page.Height, glyphs, rulings, PdfImageExtractor.Extract(page), body, graphics);
    }

    /// <summary>Analyses a page from already extracted parts (used by tests).</summary>
    internal static PdfPageModel Analyze(
        double width, double height, IReadOnlyList<PdfStyledGlyph> glyphs, List<PdfRuling> rulings,
        List<PdfImageModel> images, PdfTextStyle body, List<PdfGraphicBox>? graphics = null)
    {
        var model = new PdfPageModel(width, height);
        model.Rulings.AddRange(rulings);
        var pageArea = Math.Max(1, width * height);
        foreach (var image in images)
        {
            var centre = (image.Left + image.Right) / 2;
            if (Math.Abs(centre - width / 2) <= 0.05 * width && image.WidthPt < 0.9 * width)
                image.Alignment = PdfAlignment.Center;
        }

        var flowImages = images.Where(i => i.WidthPt * i.HeightPt < MaxFlowImageShare * pageArea).ToList();
        var otherImages = images.Except(flowImages).ToList();

        if (glyphs.Count == 0)
        {
            model.Blocks.AddRange(images);
            return model;
        }

        var lines = PdfLineBuilder.Build(glyphs);
        var tables = PdfTableDetector.Detect(lines, rulings, body, out var consumed);
        var figures = PdfFigureDetector.Detect(lines, graphics ?? [], tables, body, consumed);

        var items = lines.Where(l => !consumed.Contains(l)).ToList();
        items.AddRange(tables.Select(t => new PdfLine(t, t.Left, t.Right, t.Top, t.Bottom)));
        items.AddRange(figures.Select(f => new PdfLine(f, f.Left, f.Right, f.Top, f.Bottom)));
        items.AddRange(flowImages.Select(i => new PdfLine(i, i.Left, i.Right, i.Top, i.Bottom)));

        foreach (var block in PdfBlockSegmenter.Segment(items))
            PdfParagraphBuilder.Build(block, width, body, model.Blocks);

        JoinColumnContinuations(model.Blocks);
        for (var i = model.Blocks.Count - 1; i >= 0; i--)
        {
            if (model.Blocks[i] is PdfFigureModel figure)
            {
                model.Blocks.RemoveAt(i);
                model.Blocks.InsertRange(i, figure.Paragraphs);
            }
        }

        model.Blocks.AddRange(otherImages);
        return model;
    }

    /// <summary>
    /// A paragraph that runs from the bottom of one column to the top of the next is cut in two by the XY-cut;
    /// the halves are joined again when the first one does not end a sentence and the second starts in lower case.
    /// </summary>
    private static void JoinColumnContinuations(List<PdfBlock> blocks)
    {
        for (var i = 0; i + 1 < blocks.Count; i++)
        {
            if (blocks[i] is not PdfParagraphModel a || blocks[i + 1] is not PdfParagraphModel b)
                continue;
            if (!b.StartsBlock || b.IsListItem || a.IsListItem || Math.Abs(a.Size - b.Size) > 0.5)
                continue;
            if (b.Top <= a.Bottom + a.Size && b.Left <= a.Right)
                continue; // b is not in a new column (it is below a, in the same column)

            var end = a.Text.TrimEnd();
            var start = b.Text.TrimStart();
            if (end.Length == 0 || start.Length == 0 || end[^1] is '.' or '!' or '?' or ':' or ';' || !char.IsLower(start[0]))
                continue;

            blocks[i] = PdfParagraphBuilder.Join(a, b);
            blocks.RemoveAt(i + 1);
            i--;
        }
    }
}
