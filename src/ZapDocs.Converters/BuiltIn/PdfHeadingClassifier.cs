using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Decides which paragraphs are headings from their real size relative to the body text, and from bold.</summary>
internal static class PdfHeadingClassifier
{
    public const double DefaultBodySize = 11;

    /// <summary>
    /// Marks heading paragraphs. Returns the typical (median) size in points of Heading 1, 2 and 3
    /// (0 when the document has no heading of that level), used for the heading style defaults.
    /// </summary>
    public static double[] Apply(IEnumerable<PdfPageModel> pages, PdfTextStyle body)
    {
        var bodySize = body.SizePt > 0 ? body.SizePt : DefaultBodySize;
        var sizes = new[] { new List<double>(), new List<double>(), new List<double>() };

        foreach (var page in pages)
        foreach (var p in page.Paragraphs)
        {
            var level = Classify(p, bodySize);
            if (level == 0)
                continue;

            p.Style = level switch
            {
                1 => PdfParagraphStyle.Heading1,
                2 => PdfParagraphStyle.Heading2,
                _ => PdfParagraphStyle.Heading3,
            };
            sizes[level - 1].Add(p.Size);
        }

        return sizes.Select(Median).ToArray();
    }

    /// <summary>Returns 0 (not a heading) or the heading level 1..3.</summary>
    internal static int Classify(PdfParagraphModel p, double bodySize)
    {
        if (p.CharCount == 0 || p.CharCount > 200 || p.LineCount > 3 || p.TabStops.Count > 0)
            return 0;

        var ratio = p.Size / bodySize;
        var bold = p.BoldFraction >= 0.9;

        // "1. Item" in body size is a list entry; numbered section titles are larger or bold and still headings.
        if (p.IsListItem && ratio < 1.05)
            return 0;

        if (ratio >= 1.45)
            return 1;
        if (ratio >= 1.2 && (bold || p.CharCount <= 120))
            return 2;
        if (ratio >= 1.05 && bold && p.CharCount <= 120 && p.LineCount <= 2)
            return 3;

        // A short bold line at body size that stands alone ("Design route and score factor").
        if (ratio >= 0.95 && bold && !p.IsListItem && p.LineCount == 1 && p.CharCount <= 80 && !p.HasSibling && !EndsLikeSentence(p.Text))
            return 3;

        return 0;
    }

    private static bool EndsLikeSentence(string text)
    {
        var t = text.TrimEnd();
        return t.Length > 0 && t[^1] is '.' or ',' or ';' or ':' or '!' or '?';
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0)
            return 0;
        values.Sort();
        return values[values.Count / 2];
    }
}
