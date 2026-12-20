using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>A running header or footer line: its pieces (left, centre, right) as paragraphs.</summary>
internal sealed class PdfRunningLine
{
    public List<(PdfParagraphModel Paragraph, PdfAlignment Position)> Pieces { get; } = [];

    /// <summary>True when the PDF draws a rule under this header line (or over this footer line).</summary>
    public bool Rule { get; set; }
}

/// <summary>Page setup of the output document, measured from the PDF.</summary>
internal sealed class PdfPageSetup
{
    public double MarginLeft { get; set; } = PdfParagraphBuilder.MarginPoints;
    public double MarginRight { get; set; } = PdfParagraphBuilder.MarginPoints;
    public double MarginTop { get; set; } = PdfParagraphBuilder.MarginPoints;
    public double MarginBottom { get; set; } = PdfParagraphBuilder.MarginPoints;

    /// <summary>Distance of the header from the top edge (points).</summary>
    public double HeaderDistance { get; set; } = 36;

    /// <summary>Distance of the footer from the bottom edge (points).</summary>
    public double FooterDistance { get; set; } = 36;

    public List<PdfRunningLine> Header { get; } = [];
    public List<PdfRunningLine> Footer { get; } = [];

    /// <summary>When the first page has its own header and footer (e.g. a title page without the running header).</summary>
    public bool DifferentFirstPage { get; set; }

    public List<PdfRunningLine> FirstHeader { get; } = [];
    public List<PdfRunningLine> FirstFooter { get; } = [];

    /// <summary>Number of the first page when the PDF does not start counting at 1.</summary>
    public int? FirstPageNumber { get; set; }
}

/// <summary>
/// Document-wide layout: running headers and footers (text repeated at the same place on several pages, page numbers
/// included) move out of the body into the DOCX header and footer; the page margins, paragraph indents and right
/// alignment are measured from the text positions.
/// </summary>
internal static class PdfDocumentLayout
{
    /// <summary>Running text must sit in the top or bottom share of the page.</summary>
    private const double BandShare = 0.12;

    private static readonly Regex Digits = new(@"\d+", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static PdfPageSetup Analyze(List<PdfPageModel> pages)
    {
        var setup = new PdfPageSetup();
        if (pages.Count == 0)
            return setup;

        ExtractRunningText(pages, setup);
        MeasureMargins(pages, setup);
        ApplyIndents(pages, setup);
        ApplySpacing(pages);
        MarkFullPages(pages);
        return setup;
    }

    // ---------------------------------------------------------------- running headers and footers

    private sealed record Occurrence(int PageIndex, PdfParagraphModel Paragraph);

    private static void ExtractRunningText(List<PdfPageModel> pages, PdfPageSetup setup)
    {
        var textPages = pages.Count(p => p.Paragraphs.Any());
        if (pages.Count < 2 || textPages < 2)
            return;

        // Candidates: paragraphs in the top or bottom band, keyed by band, normalised text and position.
        var groups = new Dictionary<string, List<Occurrence>>();
        for (var pi = 0; pi < pages.Count; pi++)
        {
            var page = pages[pi];
            foreach (var p in page.Paragraphs)
            {
                if (p.LineCount > 2 || p.CharCount > 200)
                    continue;
                var top = p.Top >= page.Height * (1 - BandShare);
                var bottom = p.Bottom <= page.Height * BandShare;
                if (!top && !bottom)
                    continue;

                // Position: centred pieces by the centre, others by the edge they are aligned to (a page number
                // "9" → "10" grows to the left when right-aligned).
                var centre = (p.Left + p.Right) / 2;
                var x = Math.Abs(centre - page.Width / 2) <= 0.06 * page.Width ? "C"
                    : centre > page.Width / 2 ? "R" + Math.Round(p.Right / 12).ToString(CultureInfo.InvariantCulture)
                    : "L" + Math.Round(p.Left / 12).ToString(CultureInfo.InvariantCulture);
                var key = (top ? "H|" : "F|") + Normalize(p.Text) + "|" + Math.Round(p.FirstBaseline / 4).ToString(CultureInfo.InvariantCulture)
                          + "|" + x;
                if (!groups.TryGetValue(key, out var list))
                    groups[key] = list = [];
                if (list.All(o => o.PageIndex != pi))
                    list.Add(new Occurrence(pi, p));
            }
        }

        var needed = Math.Max(2, (int)Math.Ceiling(0.4 * textPages));
        var running = groups.Where(g => g.Value.Count >= needed).ToList();
        if (running.Count == 0)
            return;

        var removed = new HashSet<PdfParagraphModel>();
        foreach (var (_, occurrences) in running)
        {
            DetectPageNumber(occurrences, setup);
            foreach (var o in occurrences)
                removed.Add(o.Paragraph);
        }

        // The header and footer come from the page that carries most of the running pieces.
        var perPage = Enumerable.Range(0, pages.Count)
            .Select(pi => running.SelectMany(g => g.Value).Where(o => o.PageIndex == pi).Select(o => o.Paragraph).ToList())
            .ToList();
        var sample = Enumerable.Range(0, pages.Count).OrderByDescending(pi => perPage[pi].Count).ThenBy(pi => pi == 0 ? 1 : 0).First();

        BuildRunningLines(pages[sample], perPage[sample], setup.Header, setup.Footer);
        if (sample != 0 && perPage[0].Count != perPage[sample].Count)
        {
            setup.DifferentFirstPage = true;
            BuildRunningLines(pages[0], perPage[0], setup.FirstHeader, setup.FirstFooter);
        }

        var headerTops = perPage[sample].Where(p => p.Top >= pages[sample].Height / 2).Select(p => p.Top).ToList();
        if (headerTops.Count > 0)
            setup.HeaderDistance = Math.Max(12, pages[sample].Height - headerTops.Max());
        var footerBottoms = perPage[sample].Where(p => p.Top < pages[sample].Height / 2).Select(p => p.Bottom).ToList();
        if (footerBottoms.Count > 0)
            setup.FooterDistance = Math.Max(12, footerBottoms.Min());

        foreach (var page in pages)
            page.Blocks.RemoveAll(b => b is PdfParagraphModel p && removed.Contains(p));
    }

    private static string Normalize(string text) => Spaces.Replace(Digits.Replace(text, "#"), " ").Trim();

    /// <summary>A number that grows with the page index is the page number: it becomes a PAGE field.</summary>
    private static void DetectPageNumber(List<Occurrence> occurrences, PdfPageSetup setup)
    {
        var offsets = new Dictionary<(int Token, int Offset), int>();
        foreach (var o in occurrences)
        {
            var matches = Digits.Matches(o.Paragraph.Text);
            for (var t = 0; t < matches.Count; t++)
            {
                if (int.TryParse(matches[t].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < 100000)
                {
                    var key = (t, n - (o.PageIndex + 1));
                    offsets[key] = offsets.GetValueOrDefault(key) + 1;
                }
            }
        }

        if (offsets.Count == 0)
            return;
        var best = offsets.OrderByDescending(kv => kv.Value).First();
        if (best.Value < Math.Max(2, 0.8 * occurrences.Count))
            return;

        foreach (var o in occurrences)
        {
            var matches = Digits.Matches(o.Paragraph.Text);
            if (best.Key.Token < matches.Count)
                o.Paragraph.PageNumberText = matches[best.Key.Token].Value;
        }

        if (best.Key.Offset != 0 && best.Key.Offset + 1 >= 0)
            setup.FirstPageNumber = best.Key.Offset + 1;
    }

    private static void BuildRunningLines(
        PdfPageModel page, List<PdfParagraphModel> paragraphs, List<PdfRunningLine> header, List<PdfRunningLine> footer)
    {
        var margin = Math.Max(1, page.Width);
        foreach (var line in paragraphs.GroupBy(p => Math.Round(p.FirstBaseline / 3)).OrderByDescending(g => g.Key))
        {
            var pieces = line.OrderBy(p => p.Left).ToList();
            var running = new PdfRunningLine();
            foreach (var p in pieces)
            {
                var centre = (p.Left + p.Right) / 2;
                PdfAlignment position;
                if (Math.Abs(centre - page.Width / 2) <= 0.06 * margin)
                    position = PdfAlignment.Center;
                else if (centre > page.Width / 2)
                    position = PdfAlignment.Right;
                else
                    position = PdfAlignment.Left;
                running.Pieces.Add((p, position));
            }

            var isHeader = pieces[0].Top >= page.Height / 2;
            var lineTop = pieces.Max(p => p.Top);
            var lineBottom = pieces.Min(p => p.Bottom);
            var lineLeft = pieces.Min(p => p.Left);
            var lineRight = pieces.Max(p => p.Right);
            var width = Math.Max(lineRight - lineLeft, 0.5 * page.Width);
            running.Rule = page.Rulings.Any(r => r.Horizontal && r.Length >= 0.5 * width
                                                 && (isHeader
                                                     ? r.Position < lineBottom + 2 && r.Position > lineBottom - 12
                                                     : r.Position > lineTop - 2 && r.Position < lineTop + 12));
            (isHeader ? header : footer).Add(running);
        }
    }

    // ---------------------------------------------------------------- margins and indents

    private static void MeasureMargins(List<PdfPageModel> pages, PdfPageSetup setup)
    {
        var lefts = new List<double>();
        var rights = new List<double>();
        var tops = new List<double>();
        var bottoms = new List<double>();
        var width = pages[0].Width;
        var height = pages[0].Height;

        foreach (var page in pages)
        {
            var paragraphs = page.Paragraphs.ToList();
            foreach (var p in paragraphs)
            {
                lefts.Add(Math.Min(p.FirstLineLeft, p.BodyLeft));
                if (p.LineCount >= 2 && p.Alignment == PdfAlignment.Left)
                    rights.Add(p.Right);
            }

            var boxes = paragraphs.Select(p => (p.Top, p.Bottom))
                .Concat(page.Tables.Select(t => (t.Top, t.Bottom)))
                .Concat(page.Images.Select(i => (i.Top, i.Bottom)))
                .ToList();
            if (boxes.Count > 0)
            {
                tops.Add(page.Height - boxes.Max(b => b.Top));
                bottoms.Add(boxes.Min(b => b.Bottom));
            }
        }

        if (lefts.Count == 0)
            return;

        lefts.Sort();
        var left = lefts[lefts.Count / 10];
        double right;
        if (rights.Count > 0)
        {
            rights.Sort();
            right = width - rights[rights.Count - 1 - rights.Count / 10];
        }
        else
        {
            right = left; // symmetric when no paragraph shows where the right edge is
        }

        // Body text must fit: never more than 30 % of the width for one margin, at least 0.25 inch.
        left = Math.Clamp(left, 18, 0.3 * width);
        right = Math.Clamp(right, 18, 0.3 * width);
        setup.MarginLeft = left;
        setup.MarginRight = right;

        if (tops.Count > 0)
        {
            tops.Sort();
            setup.MarginTop = Math.Clamp(tops[tops.Count / 4], 18, 0.25 * height);
        }

        if (bottoms.Count > 0)
        {
            // Word's text is never exactly as tall as the PDF's; a smaller bottom margin keeps each PDF page on one
            // Word page instead of spilling a few lines onto an extra page before the page break.
            setup.MarginBottom = Math.Clamp(0.6 * bottoms.Min(), 18, 72);
        }

        setup.HeaderDistance = Math.Min(setup.HeaderDistance, Math.Max(12, setup.MarginTop - 12));
        setup.FooterDistance = Math.Min(setup.FooterDistance, Math.Max(12, setup.MarginBottom - 6));
    }

    private static void ApplyIndents(List<PdfPageModel> pages, PdfPageSetup setup)
    {
        foreach (var page in pages)
        {
            var textWidth = Math.Max(1, page.Width - setup.MarginLeft - setup.MarginRight);
            var rightEdge = page.Width - setup.MarginRight;
            foreach (var p in page.Paragraphs)
            {
                if (p.Alignment == PdfAlignment.Center || p.TabStops.Count > 0)
                    continue;

                // A single line that ends at the right margin and starts far from the left one is right-aligned
                // (dates, signatures, "Page 3 of 7").
                if (p.LineCount == 1 && !p.HasSibling && Math.Abs(p.Right - rightEdge) <= 3
                    && p.Left - setup.MarginLeft > 0.4 * textWidth)
                {
                    p.Alignment = PdfAlignment.Right;
                    continue;
                }

                var indent = p.BodyLeft - setup.MarginLeft;
                var first = p.FirstLineLeft - p.BodyLeft;
                var unit = Math.Max(1, p.Size);

                // Text of a second page column is not indented: it flows over the whole width in Word.
                if (indent > 0.25 * textWidth)
                    continue;

                p.IndentLeft = Math.Abs(indent) >= 0.5 * unit ? indent : 0;
                p.IndentFirstLine = Math.Abs(first) >= 0.5 * unit ? first : 0;
            }
        }
    }

    /// <summary>Word's single line height as a share of the font size (Times New Roman, Arial: about 1.15).</summary>
    private const double SingleLineShare = 1.15;

    /// <summary>
    /// Line spacing and the space between paragraphs come from the PDF, so that a page of the PDF takes about one
    /// page in Word (the style defaults add 6 pt after every paragraph, which pushes dense pages onto the next one).
    /// </summary>
    private static void ApplySpacing(List<PdfPageModel> pages)
    {
        var ratios = pages.SelectMany(p => p.Paragraphs)
            .Where(p => p.LineCount > 1 && p.Size > 0 && p.LinePitch > 0)
            .Select(p => p.LinePitch / p.Size)
            .Where(r => r is > 0.8 and < 3)
            .OrderBy(r => r)
            .ToList();
        var ratio = ratios.Count > 0 ? ratios[ratios.Count / 2] : SingleLineShare;

        double LineHeight(PdfParagraphModel p)
        {
            var r = p.LinePitch > 0 && p.Size > 0 ? p.LinePitch / p.Size : ratio;
            if (r is <= 0.8 or >= 3)
                r = ratio;
            return r * p.Size;
        }

        foreach (var page in pages)
        {
            foreach (var p in page.Paragraphs)
            {
                var height = LineHeight(p);
                p.LineSpacing = Math.Clamp(height / (SingleLineShare * Math.Max(1, p.Size)), 0.75, 2.5);
            }

            // Diagram label rows: exactly as far apart as in the PDF (rows of a diagram are often closer than a line).
            for (var i = 0; i < page.Blocks.Count; i++)
            {
                if (page.Blocks[i] is not PdfParagraphModel row || row.TabStops.Count == 0)
                    continue;
                var gap = i + 1 < page.Blocks.Count && page.Blocks[i + 1] is PdfParagraphModel nextRow && nextRow.TabStops.Count > 0
                    ? row.FirstBaseline - nextRow.FirstBaseline
                    : 1.2 * row.Size;
                row.ExactLineHeight = Math.Clamp(gap, 0.85 * row.Size, 3 * row.Size);
            }

            for (var i = 0; i < page.Blocks.Count; i++)
            {
                var block = page.Blocks[i];
                if (block is PdfParagraphModel first && i == 0)
                    first.SpaceBefore = 0;
                if (i + 1 >= page.Blocks.Count)
                    continue;

                var next = page.Blocks[i + 1];
                var (_, bottom, _, _) = Box(block);
                var (nTop, _, _, _) = Box(next);
                if (nTop > bottom + 2)
                    continue; // the next block starts higher up: it is in another column

                double extra;
                if (block is PdfParagraphModel { TabStops.Count: > 0, ExactLineHeight: not null } r1
                    && next is PdfParagraphModel { TabStops.Count: > 0 })
                    extra = 0; // the exact line height already holds the distance
                else if (block is PdfParagraphModel a && next is PdfParagraphModel b)
                    extra = (a.LastBaseline - b.FirstBaseline) - LineHeight(b);
                else
                    extra = bottom - nTop;
                extra = Math.Clamp(extra, 0, 48);

                if (block is PdfParagraphModel pa)
                    pa.SpaceAfter = extra;
                if (next is PdfParagraphModel pb)
                {
                    pb.SpaceBefore = 0;
                    if (block is not PdfParagraphModel)
                        pb.SpaceBefore = extra;
                }
            }
        }
    }

    /// <summary>
    /// A full page (text down to about the lowest bottom of any page) only ended because it was full: it gets no hard
    /// page break, Word paginates there by itself (a hard break could strand the few lines that Word's slightly taller
    /// text spills onto an extra page). A paragraph that runs on from a full page is joined to its continuation on the
    /// next page. Every other PDF page break is kept, so a page that ends early (end of a section, a figure page)
    /// does not pull up the start of the next page.
    /// </summary>
    private static void MarkFullPages(List<PdfPageModel> pages)
    {
        var bottoms = pages.Select(p => p.Blocks.Count == 0 ? double.MaxValue : p.Blocks.Min(b => Box(b).Bottom)).ToList();
        var lowest = bottoms.Min();
        if (lowest == double.MaxValue)
            return;

        // The bottom margin is rarely much deeper than the top margin: when no page reaches that far down (a short
        // document whose last page is the only other one), the lowest page must not count as full by itself.
        var topMargins = pages.Where(p => p.Blocks.Count > 0).Select(p => p.Height - p.Blocks.Max(b => Box(b).Top)).OrderBy(m => m).ToList();
        if (topMargins.Count > 0)
            lowest = Math.Min(lowest, 1.6 * topMargins[topMargins.Count / 2]);

        // Within about two body lines of the lowest text of the document: a shorter page ended on purpose (new chapter).
        var sizes = pages.SelectMany(p => p.Paragraphs).Select(p => p.Size).OrderBy(x => x).ToList();
        var bodySize = sizes.Count > 0 ? sizes[sizes.Count / 2] : 11;
        for (var i = 0; i < pages.Count - 1; i++)
        {
            var page = pages[i];
            var full = bottoms[i] <= lowest + 2.2 * bodySize;
            if (!full || page.Blocks.Count == 0 || pages[i + 1].Blocks.Count == 0)
                continue;

            page.Full = true; // Word breaks a full page by itself

            if (page.Blocks[^1] is PdfParagraphModel a && pages[i + 1].Blocks[0] is PdfParagraphModel b
                && a.Style == PdfParagraphStyle.Normal && b.Style == PdfParagraphStyle.Normal && a.TabStops.Count == 0 && b.TabStops.Count == 0
                && !b.IsListItem && Math.Abs(a.Size - b.Size) <= 0.5)
            {
                var end = a.Text.TrimEnd();
                var start = b.Text.TrimStart();
                if (end.Length > 0 && start.Length > 0 && end[^1] is not ('.' or '!' or '?' or ':' or ';') && char.IsLower(start[0]))
                {
                    var joined = PdfParagraphBuilder.Join(a, b);
                    joined.IndentLeft = a.IndentLeft;
                    joined.IndentFirstLine = a.IndentFirstLine;
                    joined.SpaceBefore = a.SpaceBefore;
                    joined.SpaceAfter = b.SpaceAfter;
                    joined.LineSpacing = a.LineSpacing;
                    page.Blocks[^1] = joined;
                    pages[i + 1].Blocks.RemoveAt(0);
                }
            }
        }
    }

    private static (double Top, double Bottom, double Left, double Right) Box(PdfBlock block) => block switch
    {
        PdfParagraphModel p => (p.Top, p.Bottom, p.Left, p.Right),
        PdfTableModel t => (t.Top, t.Bottom, t.Left, t.Right),
        PdfImageModel i => (i.Top, i.Bottom, i.Left, i.Right),
        _ => (0, 0, 0, 0),
    };

    /// <summary>Plain text of a running line (for logs and tests).</summary>
    public static string Text(PdfRunningLine line)
    {
        var sb = new StringBuilder();
        foreach (var (p, _) in line.Pieces)
        {
            if (sb.Length > 0)
                sb.Append('\t');
            sb.Append(p.Text);
        }

        return sb.ToString();
    }
}
