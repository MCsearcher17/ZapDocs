using System.Xml.Linq;

namespace ZapDocs.Converters.PdfStyle;

public static partial class DocxStyleRestorer
{
    private static readonly XName Body = Wx.Ns + "body";
    private static readonly XName Br = Wx.Ns + "br";
    private static readonly XName BrType = Wx.Ns + "type";
    private static readonly XName PageBreakBefore = Wx.Ns + "pageBreakBefore";
    private static readonly XName SectPr = Wx.Ns + "sectPr";

    /// <summary>
    /// Word's PDF reflow keeps only a few of the PDF's page breaks: a page that ends early (end of a section, a page
    /// with a figure) is filled with the start of the next page. Where such a page is followed by a new paragraph,
    /// that paragraph gets "page break before" again (a table: a page break at the end of the paragraph before it).
    /// A page that is full down to the bottom margin only ended because the page was full: Word's text is never
    /// exactly as tall as the PDF's, so a hard break there would leave a few spilled lines alone on an extra page.
    /// Those pages, and a paragraph that runs on from one page to the next, are left to Word's own pagination.
    /// Returns the number of breaks added.
    /// </summary>
    private static int RestorePageBreaks(PartData part, IReadOnlyList<PdfStyledGlyph> glyphs, IReadOnlyDictionary<int, double> pageHeights)
    {
        if (!part.Name.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase) || part.Match.Length == 0)
            return 0;
        var body = part.Root.Element(Body);
        if (body is null)
            return 0;

        // Page of each body-level block (top-level paragraph or table): first and last PDF page of its matched chars.
        var blocks = new List<(XElement Block, int First, int Last, int Count)>();
        var index = new Dictionary<XElement, int>();
        var offset = 0;
        foreach (var para in part.Paragraphs)
        {
            var count = para.Chars.Count;
            var block = TopLevelBlock(para.P, body);
            if (block is not null && !Wx.InTextBox(para.P))
            {
                for (var k = 0; k < count; k++)
                {
                    var m = offset + k < part.Match.Length ? part.Match[offset + k] : -1;
                    if (m < 0 || m >= glyphs.Count)
                        continue;
                    var page = glyphs[m].Page;
                    if (!index.TryGetValue(block, out var bi))
                    {
                        index[block] = bi = blocks.Count;
                        blocks.Add((block, page, page, 0));
                    }

                    var b = blocks[bi];
                    blocks[bi] = (b.Block, b.Count == 0 ? page : b.First, Math.Max(b.Last, page), b.Count + 1);
                }
            }

            offset += count;
        }

        var endsEarly = PagesEndingEarly(glyphs, pageHeights);
        var added = 0;
        var seen = 0;
        foreach (var (block, first, last, matched) in blocks)
        {
            // Stray matches (a repeated word found on another page) must not move a block: need a few chars.
            if (matched < 2)
                continue;
            if (seen > 0 && first > seen && AnyEndsEarly(endsEarly, seen, first - 1) && !HasBreakBefore(block))
            {
                if (InsertBreakBefore(block))
                    added++;
            }

            seen = Math.Max(seen, last);
        }

        return added;
    }

    private static bool AnyEndsEarly(HashSet<int> endsEarly, int fromPage, int toPage)
    {
        for (var page = fromPage; page <= toPage; page++)
        {
            if (endsEarly.Contains(page))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Pages whose text stops clearly above the bottom of the text area (page number footers left out): the author
    /// ended the page on purpose (new section, \newpage, a figure page). The bottom of the text area is the lowest
    /// text of the document, but no higher than 1.6 × the depth of the top margin (in a short document no page may
    /// reach the bottom, and the lowest page must not count as full by itself). A page without any text counts as
    /// ending early too. Returns 1-based page numbers.
    /// </summary>
    internal static HashSet<int> PagesEndingEarly(IReadOnlyList<PdfStyledGlyph> glyphs, IReadOnlyDictionary<int, double>? pageHeights = null)
    {
        var result = new HashSet<int>();
        if (glyphs.Count == 0)
            return result;

        // Text lines of every page: baseline (rounded to 1 pt) -> glyph count.
        var lines = new SortedDictionary<int, Dictionary<int, int>>();
        foreach (var g in glyphs)
        {
            if (!lines.TryGetValue(g.Page, out var page))
                lines[g.Page] = page = new Dictionary<int, int>();
            var y = (int)Math.Round(g.Baseline);
            page.TryGetValue(y, out var n);
            page[y] = n + 1;
        }

        // A running footer: the lowest line of most pages, short, always at the same height (page numbers).
        var lowestLines = lines.Values.Where(p => p.Count > 1).Select(p => p.OrderBy(kv => kv.Key).First()).ToList();
        int? footer = null;
        if (lowestLines.Count >= 2)
        {
            var common = lowestLines.Where(kv => kv.Value <= 12).GroupBy(kv => kv.Key / 2).OrderByDescending(gr => gr.Count()).FirstOrDefault();
            if (common is not null && common.Count() >= Math.Max(2, 0.6 * lowestLines.Count))
                footer = common.Max(kv => kv.Key);
        }

        bool IsFooter(int y, int count) => footer is int f && count <= 12 && Math.Abs(y - f) <= 2;

        var bottoms = new Dictionary<int, double>();
        foreach (var (page, pageLines) in lines)
        {
            var content = pageLines.Where(kv => !IsFooter(kv.Key, kv.Value)).Select(kv => (double)kv.Key).ToList();
            if (content.Count > 0)
                bottoms[page] = content.Min();
        }

        if (bottoms.Count == 0)
            return result;

        var lowest = bottoms.Values.Min();
        if (pageHeights is { Count: > 0 })
        {
            // Depth of the top margin: page height minus the highest text line (median over the pages).
            var topMargins = lines
                .Where(kv => pageHeights.ContainsKey(kv.Key) && kv.Value.Count > 0)
                .Select(kv => pageHeights[kv.Key] - kv.Value.Keys.Max())
                .Where(m => m > 0)
                .OrderBy(m => m)
                .ToList();
            if (topMargins.Count > 0)
                lowest = Math.Min(lowest, 1.6 * topMargins[topMargins.Count / 2]);
        }

        var sizes = glyphs.Select(g => g.Style.SizePt).Where(s => s > 0).OrderBy(s => s).ToList();
        var bodySize = sizes.Count > 0 ? sizes[sizes.Count / 2] : 11;
        var lastPage = glyphs.Max(g => g.Page);
        for (var page = 1; page <= lastPage; page++)
        {
            // About three body lines above the lowest text of the document: not a page that simply filled up.
            if (!bottoms.TryGetValue(page, out var bottom) || bottom > lowest + 3 * bodySize)
                result.Add(page);
        }

        return result;
    }

    private static XElement? TopLevelBlock(XElement p, XElement body)
    {
        XElement? current = p;
        while (current is not null && current.Parent != body)
            current = current.Parent;
        return current is not null && (current.Name == Wx.P || current.Name == Wx.Tbl) ? current : null;
    }

    /// <summary>True when Word already breaks the page before this block (a page break, or a section break).</summary>
    private static bool HasBreakBefore(XElement block)
    {
        var first = block.Name == Wx.P ? block : block.Descendants(Wx.P).FirstOrDefault();
        if (first?.Element(Wx.PPr)?.Element(PageBreakBefore) is { } pbb && Wx.OnOff(pbb) != false)
            return true;
        if (first is not null && first.Elements(Wx.R).TakeWhile(r => !r.Elements(Wx.T).Any())
                .Any(r => r.Elements(Br).Any(b => (string?)b.Attribute(BrType) == "page")))
            return true;

        // Anything between the previous block with text and this one: empty paragraphs with breaks, section breaks.
        foreach (var previous in block.ElementsBeforeSelf().Reverse())
        {
            if (previous.Descendants(Br).Any(b => (string?)b.Attribute(BrType) == "page"))
            {
                // A break after the last text of the previous paragraph counts; one in its middle does not.
                var lastBreak = previous.Descendants(Br).Last(b => (string?)b.Attribute(BrType) == "page");
                if (!lastBreak.ElementsAfterSelf().Any(e => e.Name == Wx.T) && !lastBreak.Parent!.ElementsAfterSelf().Any(r => r.Descendants(Wx.T).Any()))
                    return true;
            }

            if (previous.Element(Wx.PPr)?.Element(SectPr) is not null)
                return true;
            if (previous.Descendants(Wx.T).Any(t => t.Value.Trim().Length > 0))
                break;
        }

        return false;
    }

    private static bool InsertBreakBefore(XElement block)
    {
        if (block.Name == Wx.P)
        {
            var pPr = block.Element(Wx.PPr);
            if (pPr is null)
            {
                pPr = new XElement(Wx.PPr);
                block.AddFirst(pPr);
            }

            // pageBreakBefore follows pStyle, keepNext and keepLines in the schema order.
            var after = pPr.Elements().LastOrDefault(e => e.Name == Wx.PStyle || e.Name.LocalName is "keepNext" or "keepLines");
            var element = new XElement(PageBreakBefore);
            if (after is not null)
                after.AddAfterSelf(element);
            else
                pPr.AddFirst(element);
            return true;
        }

        // A table: end the paragraph before it with a page break.
        if (block.ElementsBeforeSelf().LastOrDefault() is { } previous && previous.Name == Wx.P)
        {
            previous.Add(new XElement(Wx.R, new XElement(Br, new XAttribute(BrType, "page"))));
            return true;
        }

        return false;
    }
}
