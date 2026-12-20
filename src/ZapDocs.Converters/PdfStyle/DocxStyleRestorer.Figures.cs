using System.Globalization;
using System.Xml.Linq;
using ZapDocs.Core;

namespace ZapDocs.Converters.PdfStyle;

public static partial class DocxStyleRestorer
{
    private static readonly XNamespace Wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
    private static readonly XName Wsp = Wps + "wsp";
    private static readonly XName Txbx = Wps + "txbx";
    private static readonly XName BodyPr = Wps + "bodyPr";
    private static readonly XName SpPr = Wps + "spPr";
    private static readonly XName Xfrm = Wx.A + "xfrm";
    private static readonly XName Off = Wx.A + "off";
    private static readonly XName Ext = Wx.A + "ext";
    private static readonly XName Jc = Wx.Ns + "jc";
    private static readonly XName Spacing = Wx.Ns + "spacing";
    private static readonly XName Sz = Wx.Ns + "sz";
    private static readonly XName Tab = Wx.Ns + "tab";

    /// <summary>
    /// The PDF glyph matched to every visible DOCX character, keyed by its w:t element and offset. Taken before the
    /// equation rebuild (which changes the text) so the figure fixes that run last can still look characters up.
    /// </summary>
    private sealed class GlyphLookup
    {
        private readonly Dictionary<XElement, Dictionary<int, int>> _byT = new();

        // The text of every w:t when the lookup was taken: a w:t that a later step changed (the equation rebuild
        // takes math characters out of prose text) no longer answers, its offsets are not the same any more.
        private readonly Dictionary<XElement, string> _text = new();

        public GlyphLookup(PartData part)
        {
            // The style edits rebuilt the runs: collect again (the visible characters, and so the alignment, are the same).
            var paragraphs = DocxText.Collect(part.Root);
            if (paragraphs.Sum(p => p.Chars.Count) != part.Match.Length)
                return;
            var offset = 0;
            foreach (var para in paragraphs)
            {
                foreach (var c in para.Chars)
                {
                    var m = offset < part.Match.Length ? part.Match[offset] : -1;
                    offset++;
                    if (m < 0)
                        continue;
                    if (!_byT.TryGetValue(c.T, out var map))
                    {
                        _byT[c.T] = map = new Dictionary<int, int>();
                        _text[c.T] = c.T.Value;
                    }
                    map[c.Index] = m;
                }
            }
        }

        public int Of(DocChar c) =>
            _byT.TryGetValue(c.T, out var map) && map.TryGetValue(c.Index, out var m)
            && string.Equals(_text[c.T], c.T.Value, StringComparison.Ordinal) ? m : -1;
    }

    /// <summary>
    /// Repairs the labels of figures that Word's PDF reflow takes apart. Runs after every other edit (it moves
    /// characters, which the alignment-based steps must not see). Returns the number of labels repaired.
    /// </summary>
    private static int RestoreFigureLabels(PartData part, GlyphLookup lookup, IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        var fixedCount = MergeRotatedLabels(part.Root, lookup, glyphs);
        fixedCount += MergeSplitLabelParagraphs(part.Root, lookup, glyphs);
        fixedCount += SideBySideFloats(part.Root, lookup, glyphs);
        TightenEmptyCells(part.Root);
        return fixedCount;
    }

    // ---- 1. Rotated axis labels -------------------------------------------------------------------------------

    private sealed class LabelPiece
    {
        public required XElement Shape { get; init; }
        public required XElement Xfrm { get; init; }
        public required XElement Paragraph { get; init; }
        public long X { get; init; }
        public long Y { get; init; }
        public long Cx { get; init; }
        public long Cy { get; init; }
        public double CentreX => X + Cx / 2.0;
        public double CentreY => Y + Cy / 2.0;
        public string Text { get; init; } = string.Empty;
        public int HalfPoints { get; init; }

        /// <summary>Half the length of the text along its direction: the box, or less when Word made it too wide.</summary>
        public double HalfLength => Math.Min(Cx, Math.Max(1, Text.Length) * 0.6 * HalfPoints / 2.0 * 12700) / 2.0;
    }

    /// <summary>
    /// Word writes a rotated axis label ("v_OUT (V)" turned by 90°) as one rotated text box per piece ("v", "OUT", "(",
    /// "V", ")"); each box is turned about its own centre, so the pieces end up scattered and in the wrong order.
    /// The pieces of one label are joined into a single upright text box with vertical text that spans them all.
    /// </summary>
    private static int MergeRotatedLabels(XElement root, GlyphLookup lookup, IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        var merged = 0;
        var shapes = root.Descendants(Wsp)
            .Where(s => s.Element(Txbx) is not null && !s.Ancestors(Wx.Fallback).Any())
            .ToList();
        foreach (var group in shapes.GroupBy(s => s.Parent))
        {
            foreach (var quarter in new[] { 90, 270 })
            {
                var pieces = new List<LabelPiece>();
                foreach (var shape in group)
                {
                    var piece = ReadPiece(shape, quarter);
                    if (piece is not null)
                        pieces.Add(piece);
                }

                if (pieces.Count < 2)
                    continue;

                // Reading order: bottom to top for 270° (the usual y-axis label), top to bottom for 90°.
                pieces = quarter == 270
                    ? pieces.OrderByDescending(p => p.CentreY).ToList()
                    : pieces.OrderBy(p => p.CentreY).ToList();

                var cluster = new List<LabelPiece> { pieces[0] };
                for (var i = 1; i <= pieces.Count; i++)
                {
                    var next = i < pieces.Count ? pieces[i] : null;
                    var last = cluster[^1];
                    var thickness = Math.Max(last.Cy, next?.Cy ?? 0);
                    var together = next is not null
                        && Math.Abs(next.CentreX - last.CentreX) <= thickness
                        && Math.Abs(next.CentreY - last.CentreY) - next.HalfLength - last.HalfLength <= 1.2 * thickness;
                    if (together)
                    {
                        cluster.Add(next!);
                        continue;
                    }

                    if (cluster.Count >= 2 && JoinLabel(cluster, quarter, lookup, glyphs))
                    {
                        merged++;
                        DropFallback(cluster[0].Shape);
                    }
                    if (next is not null)
                        cluster = [next];
                }
            }
        }

        return merged;
    }

    /// <summary>
    /// After the DrawingML copy of a drawing changed, its VML fallback (still the old pieces) would show in programs
    /// that read the fallback: the drawing keeps only the DrawingML copy (Word 2010 and later read it).
    /// </summary>
    private static void DropFallback(XElement inside)
    {
        var ac = inside.Ancestors(Wx.AlternateContent).LastOrDefault();
        var drawing = ac?.Element(Wx.Choice)?.Element(Drawing);
        if (ac is null || drawing is null || ac.Parent is null)
            return;
        drawing.Remove();
        ac.ReplaceWith(drawing);
    }

    private static LabelPiece? ReadPiece(XElement shape, int quarter)
    {
        var xfrm = shape.Element(SpPr)?.Element(Xfrm);
        var off = xfrm?.Element(Off);
        var ext = xfrm?.Element(Ext);
        if (xfrm is null || off is null || ext is null)
            return null;
        if (!long.TryParse((string?)xfrm.Attribute("rot"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rot))
            return null;
        var degrees = ((rot / 60000.0) % 360 + 360) % 360;
        if (Math.Abs(degrees - quarter) > 2)
            return null;

        var paragraphs = shape.Element(Txbx)!.Descendants(Wx.P).ToList();
        if (paragraphs.Count != 1)
            return null;
        var text = string.Concat(paragraphs[0].Descendants(Wx.T).Select(t => t.Value)).Trim();
        if (text.Length is 0 or > 24)
            return null;

        long Num(XElement e, string name) =>
            long.TryParse((string?)e.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
        var hp = paragraphs[0].Descendants(Sz)
            .Select(s => int.TryParse((string?)s.Attribute(Wx.Val), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0)
            .DefaultIfEmpty(0).Max();
        return new LabelPiece
        {
            Shape = shape,
            Xfrm = xfrm,
            Paragraph = paragraphs[0],
            X = Num(off, "x"),
            Y = Num(off, "y"),
            Cx = Num(ext, "cx"),
            Cy = Num(ext, "cy"),
            Text = text,
            HalfPoints = hp > 0 ? hp : 20,
        };
    }

    /// <summary>Moves the runs of every piece into the first one, sizes its box to span them all, removes the rest.</summary>
    private static bool JoinLabel(List<LabelPiece> pieces, int quarter, GlyphLookup lookup, IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        var first = pieces[0];
        var target = first.Paragraph;
        var maxHp = pieces.Max(p => p.HalfPoints);

        // Gaps: the PDF says where a word gap is; a unit in brackets after a symbol always gets one ("v_OUT (V)").
        for (var i = 1; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            var runs = piece.Paragraph.Elements(Wx.R).ToList();
            if (runs.Count == 0)
                continue;

            var previousText = string.Concat(target.Descendants(Wx.T).Select(t => t.Value));
            if (previousText.Length > 0 && !char.IsWhiteSpace(previousText[^1]) && NeedsGap(piece, previousText, lookup, glyphs))
            {
                var space = new XElement(Wx.R);
                if (target.Elements(Wx.R).LastOrDefault()?.Element(Wx.RPr) is { } lastRPr)
                {
                    var rPr = new XElement(lastRPr);
                    rPr.Element(Wx.Ns + "position")?.Remove();
                    rPr.Element(Wx.VertAlign)?.Remove();
                    space.Add(rPr);
                }
                space.Add(new XElement(Wx.T, new XAttribute(Wx.XmlSpace, "preserve"), " "));
                target.Add(space);
            }

            // A smaller piece right after a letter is a subscript ("OUT" of v_OUT): lowered, at its own size.
            var lowered = piece.HalfPoints < 0.85 * maxHp && previousText.Length > 0 && char.IsLetter(previousText.TrimEnd()[^1]);
            foreach (var run in runs)
            {
                run.Remove();
                if (lowered && run.Element(Wx.RPr)?.Element(Wx.VertAlign) is null)
                {
                    var rPr = run.Element(Wx.RPr);
                    if (rPr is null)
                    {
                        rPr = new XElement(Wx.RPr);
                        run.AddFirst(rPr);
                    }
                    var drop = Math.Max(1, (int)Math.Round(0.2 * maxHp));
                    Wx.SetRPrChild(rPr, "position", (-drop).ToString(CultureInfo.InvariantCulture));
                }
                target.Add(run);
            }

            piece.Shape.Remove();
        }

        // One line, centred in the box.
        var pPr = target.Element(Wx.PPr);
        if (pPr is null)
        {
            pPr = new XElement(Wx.PPr);
            target.AddFirst(pPr);
        }
        var spacing = pPr.Element(Spacing);
        if (spacing is null)
        {
            spacing = new XElement(Spacing);
            pPr.Add(spacing);
        }
        spacing.RemoveAttributes();
        spacing.SetAttributeValue(Wx.Ns + "before", "0");
        spacing.SetAttributeValue(Wx.Ns + "after", "0");
        spacing.SetAttributeValue(Wx.Ns + "line", "240");
        spacing.SetAttributeValue(Wx.Ns + "lineRule", "auto");
        var jc = pPr.Element(Jc);
        if (jc is null)
        {
            jc = new XElement(Jc);
            SetPPrChildInOrder(pPr, jc);
        }
        jc.SetAttributeValue(Wx.Val, "center");

        // The box: the pieces' centres give the label's extent along the text and its position across it.
        var along = pieces.Select(p => p.CentreY).ToList();
        var start = along.Min() - pieces.Max(p => p.HalfLength);
        var end = along.Max() + pieces.Max(p => p.HalfLength);
        var centreAlong = (start + end) / 2;
        var acrossCentres = pieces.Select(p => p.CentreX).OrderBy(x => x).ToList();
        var centreAcross = acrossCentres[acrossCentres.Count / 2];
        var thickness = pieces.Max(p => p.Cy);
        var length = (end - start) * 1.3 + thickness;

        // An upright box with vertical text (not a turned box): every renderer places it the same way.
        var off = first.Xfrm.Element(Off)!;
        var ext = first.Xfrm.Element(Ext)!;
        first.Xfrm.Attribute("rot")?.Remove();
        off.SetAttributeValue("x", ((long)Math.Round(centreAcross - thickness / 2.0)).ToString(CultureInfo.InvariantCulture));
        off.SetAttributeValue("y", ((long)Math.Round(centreAlong - length / 2)).ToString(CultureInfo.InvariantCulture));
        ext.SetAttributeValue("cx", thickness.ToString(CultureInfo.InvariantCulture));
        ext.SetAttributeValue("cy", ((long)Math.Round(length)).ToString(CultureInfo.InvariantCulture));
        if (first.Shape.Element(BodyPr) is { } bodyPr)
        {
            bodyPr.SetAttributeValue("vert", quarter == 270 ? "vert270" : "vert");
            bodyPr.SetAttributeValue("wrap", "square");
            bodyPr.SetAttributeValue("anchor", "ctr");
        }
        return true;
    }

    private static bool NeedsGap(LabelPiece piece, string previousText, GlyphLookup lookup, IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        var next = piece.Text;
        if (next.Length > 0 && next[0] is '(' or '[' && char.IsLetterOrDigit(previousText.TrimEnd()[^1]))
            return true;
        var chars = DocxText.Collect(piece.Paragraph).SelectMany(p => p.Chars).ToList();
        if (chars.Count == 0)
            return false;
        var m = lookup.Of(chars[0]);
        return m >= 0 && m < glyphs.Count && glyphs[m].GapBefore && !glyphs[m].LineStart;
    }

    private static readonly string[] PPrOrderNames =
    [
        "pStyle", "keepNext", "keepLines", "pageBreakBefore", "framePr", "widowControl", "numPr", "suppressLineNumbers",
        "pBdr", "shd", "tabs", "suppressAutoHyphens", "kinsoku", "wordWrap", "overflowPunct", "topLinePunct",
        "autoSpaceDE", "autoSpaceDN", "bidi", "adjustRightInd", "snapToGrid", "spacing", "ind", "contextualSpacing",
        "mirrorIndents", "suppressOverlap", "jc", "textDirection", "textAlignment", "textboxTightWrap",
        "outlineLvl", "divId", "cnfStyle", "rPr", "sectPr", "pPrChange",
    ];

    /// <summary>Adds a child to a w:pPr at its place in the CT_PPrBase order.</summary>
    private static void SetPPrChildInOrder(XElement pPr, XElement child)
    {
        var order = Array.IndexOf(PPrOrderNames, child.Name.LocalName);
        foreach (var c in pPr.Elements())
        {
            var o = c.Name.Namespace == Wx.Ns ? Array.IndexOf(PPrOrderNames, c.Name.LocalName) : -1;
            if (o > order)
            {
                c.AddBeforeSelf(child);
                return;
            }
        }
        pPr.Add(child);
    }

    // ---- 2. Labels split off into a paragraph of their own --------------------------------------------------------

    /// <summary>
    /// A label like "v_IN (V)" under a plot loses its first letter to a paragraph of its own: Word reads the lowered
    /// subscript as a new line ("v" alone, then "IN (V)" appended to the caption line next to it). Where the PDF has
    /// the lone letter right before the text that continues it on the same line, the letter is moved back there.
    /// </summary>
    private static int MergeSplitLabelParagraphs(XElement root, GlyphLookup lookup, IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        var merged = 0;
        foreach (var p in root.Descendants(Wx.P).Where(p => !Wx.InSkipped(p) && !Wx.InTextBox(p)).ToList())
        {
            if (p.Parent is null || p.Descendants(Drawing).Any())
                continue;
            if (p.ElementsAfterSelf().FirstOrDefault() is not { } q || q.Name != Wx.P || q.Descendants(Drawing).Any())
                continue;

            var pChars = DocxText.Collect(p).Where(d => d.P == p).SelectMany(d => d.Chars).ToList();
            if (pChars.Count is 0 or > 3)
                continue;
            var qPara = DocxText.Collect(q).FirstOrDefault(d => d.P == q);
            if (qPara is null)
                continue;

            // The character of q that follows the lone text in the PDF. The lone letter itself is often matched to
            // the same letter elsewhere (it is only one character), so look from q's side: the PDF glyph before a
            // character of q is the lone text's last letter, and q does not have that glyph itself.
            // Only a lowered (or smaller) continuation makes Word split a line like this.
            var n = pChars.Count;
            var at = -1;
            for (var k = 0; k < qPara.Chars.Count && at < 0; k++)
            {
                var g = lookup.Of(qPara.Chars[k]);
                if (g < n || g >= glyphs.Count)
                    continue;
                if (k > 0 && lookup.Of(qPara.Chars[k - 1]) == g - 1)
                    continue;
                var same = true;
                for (var j = 0; j < n && same; j++)
                    same = glyphs[g - n + j].Text == pChars[j].Text && (j == 0 || SameLabelLine(glyphs[g - n + j - 1], glyphs[g - n + j]));
                var before = glyphs[g - 1];
                var lowered = glyphs[g].Script != 0 || glyphs[g].Style.SizePt < 0.9 * before.Style.SizePt;
                if (same && lowered && SameLabelLine(before, glyphs[g]))
                    at = k;
            }

            if (at < 0)
                continue;

            var c = qPara.Chars[at];
            var anchor = SplitRunBefore(c);
            foreach (var run in p.Elements(Wx.R).Where(r => r.Elements(Wx.T).Any()).ToList())
            {
                run.Remove();
                anchor.AddBeforeSelf(run);
            }
            p.Remove();
            merged++;
        }

        return merged;
    }

    /// <summary>Two glyphs that follow each other on one PDF line (the second may be a lowered subscript).</summary>
    private static bool SameLabelLine(PdfStyledGlyph a, PdfStyledGlyph b)
    {
        var size = Math.Max(a.Style.SizePt, b.Style.SizePt);
        var gap = b.Left - (a.Left + a.Width);
        return a.Page == b.Page && Math.Abs(a.Baseline - b.Baseline) <= 0.6 * size && gap >= -0.2 * size && gap <= 1.5 * size;
    }

    /// <summary>Splits the run of a character so that the character starts a run; returns that run.</summary>
    private static XElement SplitRunBefore(DocChar c)
    {
        var run = c.Run;
        var children = run.Elements().Where(e => e.Name != Wx.RPr).ToList();
        if (children.Count > 0 && children[0] == c.T && c.Index == 0)
            return run;

        // Everything before the character goes into a copy of the run placed before it.
        var before = new XElement(Wx.R, run.Attributes());
        if (run.Element(Wx.RPr) is { } rPr)
            before.Add(new XElement(rPr));
        foreach (var child in children)
        {
            if (child == c.T)
            {
                if (c.Index > 0)
                {
                    var head = child.Value[..c.Index];
                    before.Add(new XElement(Wx.T, new XAttribute(Wx.XmlSpace, "preserve"), head));
                    child.Value = child.Value[c.Index..];
                    child.SetAttributeValue(Wx.XmlSpace, "preserve");
                }
                break;
            }

            child.Remove();
            before.Add(child);
        }

        run.AddBeforeSelf(before);
        return run;
    }

    // ---- 3. Text beside a floating figure -------------------------------------------------------------------------

    private static readonly XName WpAnchorName = XNamespace.Get("http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing") + "anchor";
    private static readonly XName Tc = Wx.Ns + "tc";
    private static readonly XName Tr = Wx.Ns + "tr";
    private static readonly XName Ind = Wx.Ns + "ind";
    private static readonly XName NumPr = Wx.Ns + "numPr";

    private sealed record SideBlock(XElement Element, bool Right);

    /// <summary>
    /// A figure with text beside it (LaTeX minipages, a plot next to its explanation) becomes, in Word's reflow, a
    /// floating picture that the text wraps around, plus a borderless table for whatever did not fit beside it. The
    /// text then runs under the figure and the caption ends up in the wrong place as soon as a line is longer than in
    /// the PDF. The region is rebuilt as a borderless two-column table: figure, label and caption on one side, the
    /// text that stands beside it in the PDF on the other. Returns the number of regions rebuilt.
    /// </summary>
    private static int SideBySideFloats(XElement root, GlyphLookup lookup, IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        var body = root.Element(Body);
        if (body is null)
            return 0;
        var textWidth = TextWidthTwips(body);
        if (textWidth <= 0)
            return 0;

        var rebuilt = 0;
        foreach (var p0 in body.Elements(Wx.P).ToList())
        {
            if (p0.Parent is null)
                continue;
            var anchors = p0.Descendants(WpAnchorName).Where(a => !a.Ancestors(Wx.Fallback).Any()).ToList();
            if (anchors.Count != 1 || !anchors[0].Elements().Any(e => e.Name.LocalName is "wrapSquare" or "wrapTight" or "wrapThrough"))
                continue;
            try
            {
                if (RebuildSideBySide(body, p0, anchors[0], textWidth, lookup, glyphs))
                    rebuilt++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warn($"Style restore: figure with text beside it left as Word wrote it: {ex.GetType().Name}: {ex.Message}");
            }
        }

        return rebuilt;
    }

    private static int TextWidthTwips(XElement body)
    {
        var sect = body.Elements(SectPr).LastOrDefault();
        var pgSz = sect?.Element(Wx.Ns + "pgSz");
        var pgMar = sect?.Element(Wx.Ns + "pgMar");
        int Twips(XElement? e, string name) =>
            int.TryParse((string?)e?.Attribute(Wx.Ns + name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
        return Twips(pgSz, "w") - Twips(pgMar, "left") - Twips(pgMar, "right");
    }

    /// <summary>PDF glyph indices of the visible characters inside an element (paragraphs, text boxes, cells).</summary>
    private static List<int> GlyphsOf(XElement element, GlyphLookup lookup, bool textBoxes)
    {
        var result = new List<int>();
        foreach (var para in DocxText.Collect(element))
        {
            if (!textBoxes && Wx.InTextBox(para.P) && !Wx.InTextBox(element))
                continue;
            foreach (var c in para.Chars)
            {
                var g = lookup.Of(c);
                if (g >= 0)
                    result.Add(g);
            }
        }

        return result;
    }

    private static bool RebuildSideBySide(XElement body, XElement p0, XElement anchor, int textWidth, GlyphLookup lookup,
        IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        // Where the figure is in the PDF: the text inside it (axis numbers, labels).
        var drawingRun = anchor.Ancestors(Wx.R).FirstOrDefault(r => r.Parent == p0);
        if (drawingRun is null)
            return false;
        var figureGlyphs = GlyphsOf(drawingRun, lookup, textBoxes: true);
        if (figureGlyphs.Count < 4)
            return false;
        var page = figureGlyphs.GroupBy(g => glyphs[g].Page).OrderByDescending(gr => gr.Count()).First().Key;
        figureGlyphs = figureGlyphs.Where(g => glyphs[g].Page == page).ToList();
        var figLeft = figureGlyphs.Min(g => glyphs[g].Left);
        var figRight = figureGlyphs.Max(g => glyphs[g].Left + glyphs[g].Width);
        var figBottom = figureGlyphs.Min(g => glyphs[g].Baseline);
        var pageGlyphs = glyphs.Where(g => g.Page == page).ToList();
        var pageLeft = pageGlyphs.Min(g => g.Left);
        var pageRight = pageGlyphs.Max(g => g.Left + g.Width);
        if (pageRight - pageLeft < 1)
            return false;

        // Which side of the figure every block stands on.
        int? Side(List<int> gs)
        {
            gs = gs.Where(g => glyphs[g].Page == page).ToList();
            if (gs.Count == 0)
                return null;
            // A few stray matches (a "." found elsewhere on the page) must not decide: 85 % of the glyphs do.
            var size = gs.Max(g => glyphs[g].Style.SizePt);
            var right = gs.Count(g => glyphs[g].Left >= figRight - 0.5 * size);
            var left = gs.Count(g => glyphs[g].Left + glyphs[g].Width <= figRight + 0.5 * size);
            if (right >= 0.85 * gs.Count)
                return 1;
            if (left >= 0.85 * gs.Count)
                return 0;
            return -1;
        }

        var blocks = new List<SideBlock>();
        var ownText = GlyphsOf(p0, lookup, textBoxes: false).Where(g => !figureGlyphs.Contains(g)).ToList();
        var ownSide = Side(ownText);
        if (ownSide == -1)
            return false;
        var lowestRight = double.MaxValue;
        var sizeOfLine = 12.0;
        if (ownSide == 1)
            lowestRight = ownText.Min(g => glyphs[g].Baseline);

        var cellsToSplit = new List<XElement>();
        foreach (var next in p0.ElementsAfterSelf().ToList())
        {
            if (next.Name == SectPr)
                break;
            if (next.Name == Wx.Tbl)
            {
                // A one-row borderless table that Word made for the rest of the region: left cell(s) and right cell(s).
                var rows = next.Elements(Tr).ToList();
                if (rows.Count != 1)
                    break;
                var cells = rows[0].Elements(Tc).ToList();
                var sides = cells.Select(c => Side(GlyphsOf(c, lookup, textBoxes: false))).ToList();
                if (sides.Any(sd => sd == -1) || !sides.Any(sd => sd == 1) || !sides.Any(sd => sd == 0))
                    break;
                for (var k = 0; k < cells.Count; k++)
                {
                    var right = sides[k] == 1;
                    foreach (var child in cells[k].Elements().Where(e => e.Name == Wx.P || e.Name == Wx.Tbl).ToList())
                    {
                        blocks.Add(new SideBlock(child, right));
                        if (right)
                        {
                            var gs = GlyphsOf(child, lookup, false).Where(g => glyphs[g].Page == page).ToList();
                            if (gs.Count > 0)
                                lowestRight = Math.Min(lowestRight, gs.Min(g => glyphs[g].Baseline));
                        }
                    }
                }
                cellsToSplit.Add(next);
                continue;
            }

            if (next.Name != Wx.P)
                break;
            var nextGlyphs = GlyphsOf(next, lookup, textBoxes: false);
            var side = Side(nextGlyphs);
            if (side == -1 || (side is null && nextGlyphs.Count > 0))
                break;
            if (side is null)
            {
                // Empty paragraph or a picture: stays with the text it follows.
                if (next.Descendants(Wx.T).Any(t => t.Value.Trim().Length > 0) || blocks.Count == 0)
                    break;
                blocks.Add(new SideBlock(next, blocks[^1].Right));
                continue;
            }

            var gsPage = nextGlyphs.Where(g => glyphs[g].Page == page).ToList();
            var top = gsPage.Max(g => glyphs[g].Baseline);
            sizeOfLine = Math.Max(sizeOfLine, 1.2 * gsPage.Max(g => glyphs[g].Style.SizePt));
            if (side == 0)
            {
                // Left of the figure's right edge: its label or caption, or already the text after the region.
                var limit = Math.Min(lowestRight, figBottom) - 1.5 * sizeOfLine;
                if (top < limit)
                    break;
            }
            else
            {
                lowestRight = Math.Min(lowestRight, gsPage.Min(g => glyphs[g].Baseline));
            }

            blocks.Add(new SideBlock(next, side == 1));
        }

        // Trailing empty paragraphs are not part of the region.
        while (blocks.Count > 0 && !blocks[^1].Element.Descendants(Wx.T).Any(t => t.Value.Trim().Length > 0)
               && blocks[^1].Element.Parent?.Name != Tc)
            blocks.RemoveAt(blocks.Count - 1);

        if (ownSide != 1 && !blocks.Any(b => b.Right))
            return false;
        if (lowestRight == double.MaxValue)
            return false;

        // Column widths from the PDF: the left column ends halfway between the figure and the text beside it.
        var rightTextLeft = blocks.Where(b => b.Right)
            .SelectMany(b => GlyphsOf(b.Element, lookup, false))
            .Concat(ownSide == 1 ? ownText : [])
            .Where(g => glyphs[g].Page == page)
            .Select(g => glyphs[g].Left)
            .DefaultIfEmpty(figRight)
            .Min();
        var split = (figRight + Math.Max(figRight, rightTextLeft)) / 2;
        var leftWidth = (int)Math.Round((split - pageLeft) / (pageRight - pageLeft) * textWidth);
        leftWidth = Math.Clamp(leftWidth, textWidth / 5, textWidth * 4 / 5);
        var rightWidth = textWidth - leftWidth;

        // Left cell: the figure, inline, then its label and caption.
        var leftCell = NewCell(leftWidth);
        var rightCell = NewCell(rightWidth);
        var figurePara = new XElement(Wx.P);
        if (p0.Element(Wx.PPr) is { } p0PPr)
        {
            var figPPr = new XElement(Wx.PPr, new XElement(Jc, new XAttribute(Wx.Val, "center")));
            if (p0PPr.Element(Spacing) is { } sp)
                SetPPrChildInOrder(figPPr, new XElement(sp));
            figurePara.Add(figPPr);
        }

        drawingRun.Remove();
        figurePara.Add(drawingRun);
        ToInline(drawingRun);
        leftCell.Add(figurePara);

        // p0 keeps its own text (if any) and goes to its side; its page break moves in front of the table.
        var hadBreak = p0.Element(Wx.PPr)?.Element(PageBreakBefore) is { } pbb && Wx.OnOff(pbb) != false;
        p0.Element(Wx.PPr)?.Element(PageBreakBefore)?.Remove();
        var p0HasText = p0.Descendants(Wx.T).Any(t => t.Value.Trim().Length > 0);

        var table = new XElement(Wx.Tbl,
            new XElement(Wx.TblPr,
                new XElement(Wx.Ns + "tblW", new XAttribute(Wx.Ns + "w", textWidth), new XAttribute(Wx.Ns + "type", "dxa")),
                new XElement(Wx.Ns + "tblBorders",
                    new[] { "top", "left", "bottom", "right", "insideH", "insideV" }.Select(n =>
                        new XElement(Wx.Ns + n, new XAttribute(Wx.Val, "nil")))),
                new XElement(Wx.Ns + "tblLayout", new XAttribute(Wx.Ns + "type", "fixed")),
                new XElement(Wx.Ns + "tblCellMar",
                    new XElement(Wx.Ns + "left", new XAttribute(Wx.Ns + "w", 0), new XAttribute(Wx.Ns + "type", "dxa")),
                    new XElement(Wx.Ns + "right", new XAttribute(Wx.Ns + "w", 0), new XAttribute(Wx.Ns + "type", "dxa")))),
            new XElement(Wx.Ns + "tblGrid",
                new XElement(Wx.Ns + "gridCol", new XAttribute(Wx.Ns + "w", leftWidth)),
                new XElement(Wx.Ns + "gridCol", new XAttribute(Wx.Ns + "w", rightWidth))),
            new XElement(Tr, new XElement(Wx.Ns + "trPr", new XElement(Wx.Ns + "cantSplit")), leftCell, rightCell));
        p0.AddBeforeSelf(table);

        if (p0HasText)
        {
            p0.Remove();
            (ownSide == 0 ? leftCell : rightCell).Add(p0);
        }
        else
        {
            p0.Remove();
        }

        foreach (var block in blocks)
        {
            block.Element.Remove();
            (block.Right ? rightCell : leftCell).Add(block.Element);
        }

        foreach (var t in cellsToSplit)
            t.Remove();

        FitIntoCell(leftCell);
        FitIntoCell(rightCell);
        JoinRunOnParagraphs(rightCell, lookup, glyphs);
        foreach (var cell in new[] { leftCell, rightCell })
        {
            if (!cell.Elements(Wx.P).Any())
                cell.Add(new XElement(Wx.P));
            // A cell must end with a paragraph.
            if (cell.Elements().Last().Name != Wx.P)
                cell.Add(new XElement(Wx.P));
        }

        // The text after the region keeps its distance from the caption.
        foreach (var cell in new[] { leftCell, rightCell })
        {
            var last = cell.Elements(Wx.P).Last();
            var pPr = last.Element(Wx.PPr);
            if (pPr is null)
            {
                pPr = new XElement(Wx.PPr);
                last.AddFirst(pPr);
            }
            var spacing = pPr.Element(Spacing);
            if (spacing is null)
            {
                spacing = new XElement(Spacing);
                SetPPrChildInOrder(pPr, spacing);
            }
            var after = int.TryParse((string?)spacing.Attribute(Wx.Ns + "after"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
            if (after < 160)
                spacing.SetAttributeValue(Wx.Ns + "after", "160");
        }

        if (hadBreak)
            InsertBreakBefore(table);
        return true;
    }

    private static XElement NewCell(int width) =>
        new(Tc, new XElement(Wx.Ns + "tcPr",
            new XElement(Wx.Ns + "tcW", new XAttribute(Wx.Ns + "w", width), new XAttribute(Wx.Ns + "type", "dxa"))));

    /// <summary>Indents that Word measured from the page margin make no sense inside a column: they go.</summary>
    private static void FitIntoCell(XElement cell)
    {
        foreach (var p in cell.Elements(Wx.P))
        {
            var pPr = p.Element(Wx.PPr);
            var ind = pPr?.Element(Ind);
            if (ind is null)
                continue;
            ind.Attribute(Wx.Ns + "right")?.Remove();
            ind.Attribute(Wx.Ns + "end")?.Remove();
            if (pPr!.Element(NumPr) is null)
            {
                ind.Attribute(Wx.Ns + "left")?.Remove();
                ind.Attribute(Wx.Ns + "start")?.Remove();
                ind.Attribute(Wx.Ns + "hanging")?.Remove();
            }
            if (!ind.Attributes().Any())
                ind.Remove();
        }
    }

    /// <summary>Joins a paragraph that Word ended at the figure's edge to its continuation (the PDF has no break there).</summary>
    private static void JoinRunOnParagraphs(XElement cell, GlyphLookup lookup, IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        var columnRight = GlyphsOf(cell, lookup, false).Select(g => glyphs[g].Left + glyphs[g].Width).DefaultIfEmpty(0).Max();
        var paragraphs = cell.Elements(Wx.P).ToList();
        for (var i = paragraphs.Count - 1; i > 0; i--)
        {
            var a = paragraphs[i - 1];
            var b = paragraphs[i];
            if (b.Element(Wx.PPr)?.Element(NumPr) is not null || a.Descendants(Drawing).Any() || b.Descendants(Drawing).Any())
                continue;
            var aChars = DocxText.Collect(a).Where(d => d.P == a).SelectMany(d => d.Chars).ToList();
            var bChars = DocxText.Collect(b).Where(d => d.P == b).SelectMany(d => d.Chars).ToList();
            if (aChars.Count == 0 || bChars.Count == 0)
                continue;
            var ga = lookup.Of(aChars[^1]);
            var gb = lookup.Of(bChars[0]);
            if (ga < 0 || gb <= ga || !char.IsLower(bChars[0].Text[0]) || aChars[^1].Text is ":" or "." or ";")
                continue;

            // The next line of the same column: one line lower on the same page (the figure's own text may come
            // between the two in the PDF's content order).
            var drop = glyphs[ga].Baseline - glyphs[gb].Baseline;
            var size = glyphs[ga].Style.SizePt;
            if (glyphs[ga].Page != glyphs[gb].Page || drop < 0.6 * size || drop > 1.8 * size)
                continue;
            if (IsCentredOrRight(a) || IsCentredOrRight(b))
                continue;

            // Word ended the line where the PDF line ends at the column's right edge: the text runs on.
            var lineEnd = glyphs[ga].Left + glyphs[ga].Width;
            if (columnRight - lineEnd > 3 * glyphs[ga].Style.SizePt)
                continue;

            var space = new XElement(Wx.R);
            if (b.Elements(Wx.R).FirstOrDefault()?.Element(Wx.RPr) is { } rPr)
                space.Add(new XElement(rPr));
            space.Add(new XElement(Wx.T, new XAttribute(Wx.XmlSpace, "preserve"), " "));
            a.Add(space);
            foreach (var run in b.Elements(Wx.R).ToList())
            {
                run.Remove();
                a.Add(run);
            }
            b.Remove();
        }
    }

    private static bool IsCentredOrRight(XElement p) =>
        Wx.ValOf(p.Element(Wx.PPr), Jc) is "center" or "right" or "end";

    /// <summary>Turns the floating drawing of a run into an inline one (no wrapping, it sits in its paragraph).</summary>
    private static void ToInline(XElement run)
    {
        // Keep the DrawingML choice only: the VML fallback is an absolutely positioned copy.
        foreach (var ac in run.Elements(Wx.AlternateContent).ToList())
        {
            var drawing = ac.Element(Wx.Choice)?.Element(Drawing);
            if (drawing is null)
                continue;
            drawing.Remove();
            ac.ReplaceWith(drawing);
        }

        foreach (var anchor in run.Descendants(WpAnchorName).ToList())
        {
            var inline = new XElement(WpNs + "inline",
                new XAttribute("distT", 0), new XAttribute("distB", 0), new XAttribute("distL", 0), new XAttribute("distR", 0));
            foreach (var name in new[] { "extent", "effectExtent", "docPr", "cNvGraphicFramePr" })
            {
                if (anchor.Element(WpNs + name) is { } e)
                    inline.Add(new XElement(e));
            }
            if (anchor.Element(Wx.A + "graphic") is { } graphic)
                inline.Add(new XElement(graphic));
            anchor.ReplaceWith(inline);
        }
    }

    // ---- 4. Empty table cells ---------------------------------------------------------------------------------

    /// <summary>
    /// Word gives the empty paragraph of an empty cell the default 8 pt space after, so every row with an empty cell
    /// is taller than in the PDF (and the table can no longer fit where it did). Such paragraphs get no spacing.
    /// </summary>
    private static void TightenEmptyCells(XElement root)
    {
        foreach (var tc in root.Descendants(Tc).Where(c => !Wx.InSkipped(c)))
        {
            var paragraphs = tc.Elements(Wx.P).ToList();
            if (paragraphs.Count == 0 || tc.Elements().Any(e => e.Name == Wx.Tbl))
                continue;
            if (paragraphs.Any(p => p.Descendants(Wx.T).Any(t => t.Value.Length > 0) || p.Descendants(Drawing).Any()))
                continue;
            foreach (var p in paragraphs)
            {
                var pPr = p.Element(Wx.PPr);
                if (pPr is null)
                {
                    pPr = new XElement(Wx.PPr);
                    p.AddFirst(pPr);
                }
                var spacing = pPr.Element(Spacing);
                if (spacing is null)
                {
                    spacing = new XElement(Spacing);
                    SetPPrChildInOrder(pPr, spacing);
                }
                spacing.SetAttributeValue(Wx.Ns + "before", "0");
                spacing.SetAttributeValue(Wx.Ns + "after", "0");
            }
        }
    }
}
