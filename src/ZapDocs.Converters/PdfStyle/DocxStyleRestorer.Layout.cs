using System.Globalization;
using System.Xml.Linq;

namespace ZapDocs.Converters.PdfStyle;

/// <summary>
/// Layout repairs for Word's PDF Reflow output that only become visible once the real fonts are back:
/// thin rules that push text away, and table columns sized for the substitute font.
/// </summary>
public static partial class DocxStyleRestorer
{
    private static readonly XNamespace WpNs = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace W10Ns = "urn:schemas-microsoft-com:office:word";

    /// <summary>Shapes thinner than this (EMU, 3 pt) in one direction are rules/lines.</summary>
    private const long ThinShapeEmu = 3 * 12700;

    /// <summary>Default left/right cell margin of a Word table (twips).</summary>
    private const int DefaultCellMarginTwips = 108;

    /// <summary>Extra room so a cell that was one line in the PDF stays one line (twips, 2 pt).</summary>
    private const int CellSlackTwips = 40;

    /// <summary>
    /// Word anchors the rule under a running header (and other drawn lines) with "square" text wrapping. A rule as
    /// wide as the text column then pushes the header text below it, although in the PDF the text sits above the
    /// line. Lines never displace text in a PDF, so thin anchored shapes get no text wrapping (both the DrawingML
    /// shape and its VML fallback). Returns the number of shapes changed.
    /// </summary>
    private static int UnwrapThinRules(XElement root)
    {
        var changed = 0;
        foreach (var anchor in root.Descendants(WpNs + "anchor").ToList())
        {
            var extent = anchor.Element(WpNs + "extent");
            if (extent is null
                || !long.TryParse((string?)extent.Attribute("cx"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cx)
                || !long.TryParse((string?)extent.Attribute("cy"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cy))
                continue;
            if (Math.Min(cx, cy) >= ThinShapeEmu)
                continue;

            var wrap = anchor.Elements().FirstOrDefault(e => e.Name.Namespace == WpNs && e.Name.LocalName.StartsWith("wrap", StringComparison.Ordinal));
            if (wrap is null || wrap.Name.LocalName == "wrapNone")
                continue;

            wrap.ReplaceWith(new XElement(WpNs + "wrapNone"));
            changed++;

            // The VML copy Word keeps for older readers: same shape, same fix.
            var fallback = anchor.Ancestors(Wx.Mc + "AlternateContent").FirstOrDefault()?.Element(Wx.Mc + "Fallback");
            if (fallback != null)
            {
                foreach (var vmlWrap in fallback.Descendants(W10Ns + "wrap"))
                    vmlWrap.SetAttributeValue("type", "none");
            }
        }
        return changed;
    }

    /// <summary>
    /// Word sizes table columns for the font it substituted. With the real font back, a cell that was one line in the
    /// PDF can wrap ("Allowed change of V_O" broke before V_O). The PDF tells us how wide each one-line cell text
    /// really is; columns that are too narrow for it (plus cell margins) are widened. Returns the number of columns.
    /// </summary>
    private static int WidenTableColumns(PartData part, IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        // Width (twips) of every paragraph whose text is a single PDF line.
        var widths = new Dictionary<XElement, int>();
        var offset = 0;
        foreach (var para in part.Paragraphs)
        {
            var count = para.Chars.Count;
            var width = OneLineWidthTwips(part.Match, offset, count, glyphs);
            if (width > 0)
                widths[para.P] = width;
            offset += count;
        }
        if (widths.Count == 0)
            return 0;

        var widened = 0;
        foreach (var tbl in part.Root.Descendants(Wx.Tbl).ToList())
        {
            var gridCols = tbl.Element(Wx.Ns + "tblGrid")?.Elements(Wx.Ns + "gridCol").ToList();
            if (gridCols is null || gridCols.Count == 0)
                continue;

            var colWidths = gridCols.Select(g => TwipsOf(g)).ToArray();
            var needed = new int[colWidths.Length];
            var tableMargins = CellMargins(tbl.Element(Wx.TblPr)?.Element(Wx.Ns + "tblCellMar"));

            foreach (var tr in tbl.Elements(Wx.Ns + "tr"))
            {
                var col = 0;
                foreach (var tc in tr.Elements(Wx.Ns + "tc"))
                {
                    var tcPr = tc.Element(Wx.Ns + "tcPr");
                    var span = Math.Max(1, (int?)ParseInt(Wx.ValOf(tcPr, Wx.Ns + "gridSpan")) ?? 1);
                    if (span == 1 && col < needed.Length)
                    {
                        var margins = CellMargins(tcPr?.Element(Wx.Ns + "tcMar"), tableMargins);
                        foreach (var p in tc.Elements(Wx.P))
                        {
                            if (widths.TryGetValue(p, out var w))
                                needed[col] = Math.Max(needed[col], w + margins + CellSlackTwips);
                        }
                    }
                    col += span;
                }
            }

            var delta = 0;
            for (var c = 0; c < colWidths.Length; c++)
            {
                if (colWidths[c] <= 0 || needed[c] <= colWidths[c])
                    continue;
                delta += needed[c] - colWidths[c];
                colWidths[c] = needed[c];
                gridCols[c].SetAttributeValue(Wx.Ns + "w", colWidths[c].ToString(CultureInfo.InvariantCulture));
                widened++;
            }
            if (delta == 0)
                continue;

            // Keep tcW and tblW consistent with the grid.
            foreach (var tr in tbl.Elements(Wx.Ns + "tr"))
            {
                var col = 0;
                foreach (var tc in tr.Elements(Wx.Ns + "tc"))
                {
                    var tcPr = tc.Element(Wx.Ns + "tcPr");
                    var span = Math.Max(1, (int?)ParseInt(Wx.ValOf(tcPr, Wx.Ns + "gridSpan")) ?? 1);
                    var tcW = tcPr?.Element(Wx.Ns + "tcW");
                    if (tcW != null && (string?)tcW.Attribute(Wx.Ns + "type") == "dxa" && col + span <= colWidths.Length)
                    {
                        var sum = 0;
                        for (var k = col; k < col + span; k++)
                            sum += colWidths[k];
                        tcW.SetAttributeValue(Wx.Ns + "w", sum.ToString(CultureInfo.InvariantCulture));
                    }
                    col += span;
                }
            }

            var tblW = tbl.Element(Wx.TblPr)?.Element(Wx.Ns + "tblW");
            if (tblW != null && (string?)tblW.Attribute(Wx.Ns + "type") == "dxa")
                tblW.SetAttributeValue(Wx.Ns + "w", (TwipsOf(tblW) + delta).ToString(CultureInfo.InvariantCulture));
        }
        return widened;
    }

    /// <summary>
    /// Width in twips of a paragraph's text when all its matched glyphs lie on one PDF line, else 0.
    /// Times New Roman, Arial and Courier New are metric-compatible with the PDF fonts they replace, so the PDF width
    /// is the DOCX width, scaled by the half-point rounding of the size (10.91 pt → 11 pt).
    /// </summary>
    private static int OneLineWidthTwips(int[] match, int offset, int count, IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        double left = double.MaxValue, right = double.MinValue, scale = 1;
        var page = -1;
        var first = -1;
        for (var k = 0; k < count && offset + k < match.Length; k++)
        {
            var j = match[offset + k];
            if (j < 0 || j >= glyphs.Count)
                continue;
            var g = glyphs[j];
            if (first < 0)
            {
                first = j;
                page = g.Page;
            }
            else if (g.Page != page || (g.LineStart && j != first))
            {
                return 0; // more than one PDF line: Word may wrap it as the PDF did
            }

            left = Math.Min(left, g.Left);
            right = Math.Max(right, g.Left + g.Width);
            if (g.Script == 0 && g.Style.SizePt > 0)
                scale = Math.Max(scale, g.Style.HalfPoints / (2 * g.Style.SizePt));
        }

        if (first < 0 || right <= left)
            return 0;
        return (int)Math.Ceiling((right - left) * scale * 20);
    }

    /// <summary>
    /// Removes Word's Calibri-fitted horizontal scaling and character spacing from every run of a restyled paragraph,
    /// including the whitespace-only runs between words that have no PDF glyph and are not rebuilt.
    /// Runs of nested paragraphs (text boxes anchored in this one) are left to their own paragraph.
    /// </summary>
    private static void DropCalibriFit(XElement p)
    {
        foreach (var run in p.Descendants(Wx.R))
        {
            if (run.Ancestors(Wx.P).FirstOrDefault() != p)
                continue;
            var rPr = run.Element(Wx.RPr);
            rPr?.Element(Wx.Ns + "w")?.Remove();
            rPr?.Element(Wx.Ns + "spacing")?.Remove();
        }
    }

    private static int CellMargins(XElement? mar, int fallback = 2 * DefaultCellMarginTwips)
    {
        if (mar is null)
            return fallback;
        int Side(string a, string b)
        {
            var e = mar.Element(Wx.Ns + a) ?? mar.Element(Wx.Ns + b);
            return e != null && (string?)e.Attribute(Wx.Ns + "type") is null or "dxa" ? TwipsOf(e) : DefaultCellMarginTwips;
        }
        return Side("left", "start") + Side("right", "end");
    }

    private static int TwipsOf(XElement? e) =>
        int.TryParse((string?)e?.Attribute(Wx.Ns + "w"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static int? ParseInt(string? s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
}
