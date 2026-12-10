namespace ZapDocs.Converters.BuiltIn;

/// <summary>Decides which paragraphs are headings from their size relative to the body text of the whole document.</summary>
internal static class PdfHeadingClassifier
{
    public const double DefaultBodySize = 11;

    /// <summary>Most common font size, weighted by character count, over all pages.</summary>
    public static double DetectBodySize(IEnumerable<PdfPageModel> pages)
    {
        var sizes = new Dictionary<double, int>();
        foreach (var page in pages)
        foreach (var paragraph in page.Paragraphs)
        foreach (var run in paragraph.Runs)
            sizes[run.Size] = sizes.GetValueOrDefault(run.Size) + run.Text.Length;

        return sizes.Count == 0
            ? DefaultBodySize
            : sizes.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First().Key;
    }

    public static void Apply(IEnumerable<PdfPageModel> pages, double bodySize)
    {
        if (bodySize <= 0)
            bodySize = DefaultBodySize;

        foreach (var page in pages)
        foreach (var p in page.Paragraphs)
        {
            if (p.IsListItem)
                continue;

            var ratio = p.Size / bodySize;
            if (ratio >= 1.5 && p.CharCount <= 250)
                p.Style = PdfParagraphStyle.Heading1;
            else if (ratio >= 1.25 && p.CharCount <= 250)
                p.Style = PdfParagraphStyle.Heading2;
            else if (ratio >= 1.1 && p.Bold && p.CharCount < 120)
                p.Style = PdfParagraphStyle.Heading3;
        }
    }
}
