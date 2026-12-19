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
    /// with a figure) is filled with the start of the next page. Where a PDF page starts with a new paragraph,
    /// that paragraph gets "page break before" again (a table: a page break at the end of the paragraph before it).
    /// A paragraph that runs on from one page to the next is left alone. Returns the number of breaks added.
    /// </summary>
    private static int RestorePageBreaks(PartData part, IReadOnlyList<PdfStyledGlyph> glyphs)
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

        var added = 0;
        var seen = 0;
        foreach (var (block, first, last, matched) in blocks)
        {
            // Stray matches (a repeated word found on another page) must not move a block: need a few chars.
            if (matched < 2)
                continue;
            if (seen > 0 && first > seen && !HasBreakBefore(block))
            {
                if (InsertBreakBefore(block))
                    added++;
            }

            seen = Math.Max(seen, last);
        }

        return added;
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
