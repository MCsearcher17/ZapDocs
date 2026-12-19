using System.Globalization;
using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>
/// One visual text line of a page, built from the styled glyph stream (PDF coordinates, y grows upwards).
/// Glyphs are in left-to-right order; sub/superscript glyphs carry the size of the surrounding line text.
/// </summary>
internal sealed class PdfLine
{
    /// <summary>Creates a line from glyphs and computes its geometry.</summary>
    public PdfLine(List<PdfStyledGlyph> glyphs)
    {
        Glyphs = glyphs;
        Recompute();
    }

    /// <summary>
    /// Creates a placeholder "line" that stands for a table or an image during the XY-cut, so that it takes its
    /// place in the reading order. It has no glyphs and no size.
    /// </summary>
    public PdfLine(PdfBlock block, double left, double right, double top, double bottom)
    {
        Glyphs = [];
        Block = block;
        Left = left;
        Right = right;
        Top = top;
        Bottom = bottom;
        Baseline = top;
    }

    /// <summary>The table or image this placeholder stands for; null for a text line.</summary>
    public PdfBlock? Block { get; }

    /// <summary>The glyphs of the line, left to right.</summary>
    public List<PdfStyledGlyph> Glyphs { get; }

    /// <summary>Left edge of the first glyph.</summary>
    public double Left { get; private set; }

    /// <summary>Right edge of the right-most glyph.</summary>
    public double Right { get; private set; }

    /// <summary>Baseline of the line text (script glyphs excluded).</summary>
    public double Baseline { get; private set; }

    /// <summary>Dominant size of the line text in points (script glyphs excluded).</summary>
    public double Size { get; private set; }

    /// <summary>Approximate top of the line box.</summary>
    public double Top { get; private set; }

    /// <summary>Approximate bottom of the line box.</summary>
    public double Bottom { get; private set; }

    /// <summary>True when another line sits on the same baseline (table cell, column, running header).</summary>
    public bool HasSibling { get; set; }

    /// <summary>Share of the glyphs that are bold (0..1).</summary>
    public double BoldFraction { get; private set; }

    /// <summary>True when (almost) every glyph is bold.</summary>
    public bool IsBold => BoldFraction >= 0.9;

    /// <summary>Recomputes geometry after the glyph list changed and re-applies the line size to script glyphs.</summary>
    public void Recompute()
    {
        double left = double.MaxValue, right = double.MinValue;
        var baselines = new List<double>(Glyphs.Count);
        var sizes = new Dictionary<int, int>();
        var allSizes = new Dictionary<int, int>();
        var bold = 0;
        foreach (var g in Glyphs)
        {
            left = Math.Min(left, g.Left);
            right = Math.Max(right, g.Left + g.Width);
            if (g.Style.Bold)
                bold++;
            var hp = Math.Max(2, g.Style.HalfPoints);
            allSizes[hp] = allSizes.GetValueOrDefault(hp) + 1;
            if (g.Script == 0)
            {
                baselines.Add(g.Baseline);
                sizes[hp] = sizes.GetValueOrDefault(hp) + 1;
            }
        }

        if (baselines.Count == 0)
            baselines.AddRange(Glyphs.Select(g => g.Baseline));
        baselines.Sort();
        var pool = sizes.Count > 0 ? sizes : allSizes;
        var best = pool.OrderByDescending(kv => kv.Value).ThenByDescending(kv => kv.Key).First().Key;

        Left = left;
        Right = right;
        Baseline = baselines[baselines.Count / 2];
        Size = best / 2.0;
        Top = Baseline + 0.8 * Size;
        Bottom = Baseline - 0.25 * Size;
        BoldFraction = Glyphs.Count == 0 ? 0 : (double)bold / Glyphs.Count;

        for (var i = 0; i < Glyphs.Count; i++)
        {
            var g = Glyphs[i];
            if (g.Script != 0 && sizes.Count > 0)
                Glyphs[i] = g with { Style = g.Style with { SizePt = Size } };
        }
    }

    /// <summary>The first <paramref name="maxGlyphs"/> glyphs as text, with spaces at word gaps (for list-marker tests).</summary>
    public string StartText(int maxGlyphs)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < Glyphs.Count && i < maxGlyphs; i++)
        {
            if (i > 0 && Glyphs[i].GapBefore)
                sb.Append(' ');
            sb.Append(Glyphs[i].Text);
        }

        return sb.ToString();
    }

    /// <inheritdoc />
    public override string ToString() =>
        Baseline.ToString("0.#", CultureInfo.InvariantCulture) + ": " + StartText(40);
}

/// <summary>A formatted piece of text inside a paragraph (family already resolved, never empty).</summary>
/// <param name="Text">Cleaned text (ligatures expanded, diacritics composed).</param>
/// <param name="Family">Windows font family.</param>
/// <param name="Size">Size in points of the surrounding text (script runs carry the line size).</param>
/// <param name="Bold">Bold.</param>
/// <param name="Italic">Italic.</param>
/// <param name="Script">0 normal, 1 superscript, -1 subscript.</param>
internal sealed record PdfRun(string Text, string Family, double Size, bool Bold, bool Italic, int Script)
{
    /// <summary>Size in Word half-points.</summary>
    public int HalfPoints => (int)Math.Round(Size * 2, MidpointRounding.AwayFromZero);
}

internal enum PdfParagraphStyle
{
    Normal,
    Heading1,
    Heading2,
    Heading3,
}

internal enum PdfAlignment
{
    Left,
    Center,
    Right,
}

/// <summary>A piece of page content in reading order: a paragraph, a table or an image.</summary>
internal abstract class PdfBlock
{
}

/// <summary>Horizontal alignment of a paragraph.</summary>
/// <summary>A paragraph of the output document, in neutral form.</summary>
internal sealed class PdfParagraphModel : PdfBlock
{
    /// <summary>Creates a paragraph and derives dominant size and bold share from the runs.</summary>
    public PdfParagraphModel(List<PdfRun> runs, double left, double right, bool isListItem, int lineCount, bool hasSibling)
    {
        Runs = runs;
        Left = left;
        Right = right;
        IsListItem = isListItem;
        LineCount = lineCount;
        HasSibling = hasSibling;

        var sizes = new Dictionary<int, int>();
        var boldChars = 0;
        var total = 0;
        foreach (var run in runs)
        {
            var n = run.Text.Length;
            total += n;
            if (run.Bold)
                boldChars += n;
            if (run.Script == 0)
                sizes[run.HalfPoints] = sizes.GetValueOrDefault(run.HalfPoints) + n;
        }

        CharCount = total;
        BoldFraction = total == 0 ? 0 : (double)boldChars / total;
        Size = sizes.Count == 0
            ? runs[0].Size
            : sizes.OrderByDescending(kv => kv.Value).ThenByDescending(kv => kv.Key).First().Key / 2.0;
    }

    public List<PdfRun> Runs { get; }

    /// <summary>Dominant font size (points), weighted by character count.</summary>
    public double Size { get; }

    /// <summary>Share of bold characters (0..1).</summary>
    public double BoldFraction { get; }

    public double Left { get; }
    public double Right { get; }
    public bool IsListItem { get; }
    public int LineCount { get; }

    /// <summary>Top of the first line (PDF coordinates, y up).</summary>
    public double Top { get; init; }

    /// <summary>Bottom of the last line.</summary>
    public double Bottom { get; init; }

    /// <summary>Baseline of the first line.</summary>
    public double FirstBaseline { get; init; }

    /// <summary>Baseline of the last line.</summary>
    public double LastBaseline { get; init; }

    /// <summary>Distance between the baselines of consecutive lines (0 for a one-line paragraph).</summary>
    public double LinePitch => LineCount > 1 ? (FirstBaseline - LastBaseline) / (LineCount - 1) : 0;

    /// <summary>Space before / after in points measured from the PDF (null: style default).</summary>
    public double? SpaceBefore { get; set; }

    /// <summary>Space after in points measured from the PDF (null: style default).</summary>
    public double? SpaceAfter { get; set; }

    /// <summary>Exact line height in points (diagram label rows); wins over <see cref="LineSpacing"/>.</summary>
    public double? ExactLineHeight { get; set; }

    /// <summary>Line spacing as a multiple of single spacing (null: style default).</summary>
    public double? LineSpacing { get; set; }

    /// <summary>Left edge of the first line.</summary>
    public double FirstLineLeft { get; init; }

    /// <summary>Left edge of the following lines (the first line's left edge for a one-line paragraph).</summary>
    public double BodyLeft { get; init; }

    /// <summary>Left indent from the page margin (points; negative into the margin).</summary>
    public double IndentLeft { get; set; }

    /// <summary>First-line indent relative to <see cref="IndentLeft"/> (points; negative for a hanging indent).</summary>
    public double IndentFirstLine { get; set; }

    /// <summary>
    /// Absolute x positions (PDF points) of left tab stops; the runs contain a tab ("\t") before each piece.
    /// Used for the label rows of diagrams. Empty for ordinary paragraphs.
    /// </summary>
    public List<double> TabStops { get; } = [];

    /// <summary>True for the first paragraph of a text block of the XY-cut (a column or band starts here).</summary>
    public bool StartsBlock { get; init; }

    /// <summary>A page number field replaces this text in a running header or footer (null: none).</summary>
    public string? PageNumberText { get; set; }

    /// <summary>True when the paragraph's line has a neighbour on the same baseline (table-like layout).</summary>
    public bool HasSibling { get; }

    public int CharCount { get; }

    /// <summary>The plain text of all runs.</summary>
    public string Text => string.Concat(Runs.Select(r => r.Text));

    public PdfParagraphStyle Style { get; set; } = PdfParagraphStyle.Normal;
    public PdfAlignment Alignment { get; set; } = PdfAlignment.Left;
}

/// <summary>An image to embed, already encoded as PNG or JPEG. Sizes are in PDF points.</summary>
internal sealed class PdfImageModel : PdfBlock
{
    public PdfImageModel(byte[] data, bool isPng, double widthPt, double heightPt, double top, double left = 0)
    {
        Data = data;
        IsPng = isPng;
        WidthPt = widthPt;
        HeightPt = heightPt;
        Top = top;
        Left = left;
    }

    public double Left { get; }
    public double Right => Left + WidthPt;
    public double Bottom => Top - HeightPt;

    /// <summary>The image is centred on the page.</summary>
    public PdfAlignment Alignment { get; set; } = PdfAlignment.Left;

    public byte[] Data { get; }
    public bool IsPng { get; }
    public double WidthPt { get; }
    public double HeightPt { get; }
    public double Top { get; }
}

/// <summary>Everything extracted from one PDF page.</summary>
internal sealed class PdfPageModel
{
    public PdfPageModel(double width, double height)
    {
        Width = width;
        Height = height;
    }

    public double Width { get; }
    public double Height { get; }

    /// <summary>Paragraphs, tables and images in reading order.</summary>
    public List<PdfBlock> Blocks { get; } = [];

    /// <summary>
    /// True when the text runs down to the bottom margin: Word then breaks the page by itself, and a hard page break
    /// would leave an almost empty page whenever Word's text is a little taller than the PDF's.
    /// </summary>
    public bool Full { get; set; }

    /// <summary>The straight horizontal and vertical lines drawn on the page.</summary>
    public List<PdfRuling> Rulings { get; } = [];

    /// <summary>The paragraphs of the page body (not those inside tables), in reading order.</summary>
    public IEnumerable<PdfParagraphModel> Paragraphs => Blocks.OfType<PdfParagraphModel>();

    /// <summary>The tables of the page, in reading order.</summary>
    public IEnumerable<PdfTableModel> Tables => Blocks.OfType<PdfTableModel>();

    /// <summary>The images of the page, in reading order.</summary>
    public IEnumerable<PdfImageModel> Images => Blocks.OfType<PdfImageModel>();
}

/// <summary>
/// The labels of a vector diagram: one paragraph per text row, the labels of a row placed with tab stops at their
/// x position. Placed in the reading order like a table, then replaced by its paragraphs.
/// </summary>
internal sealed class PdfFigureModel : PdfBlock
{
    public PdfFigureModel(double left, double right, double top, double bottom)
    {
        Left = left;
        Right = right;
        Top = top;
        Bottom = bottom;
    }

    public double Left { get; }
    public double Right { get; }
    public double Top { get; }
    public double Bottom { get; }
    public List<PdfParagraphModel> Paragraphs { get; } = [];
}

/// <summary>Vertical merge state of a table cell (w:vMerge).</summary>
internal enum PdfVerticalMerge
{
    None,
    Restart,
    Continue,
}

/// <summary>One cell of a table row. A cell covering several grid columns has <see cref="ColumnSpan"/> &gt; 1.</summary>
internal sealed class PdfTableCell
{
    public PdfTableCell(int column, int columnSpan)
    {
        Column = column;
        ColumnSpan = columnSpan;
    }

    /// <summary>First grid column.</summary>
    public int Column { get; }

    /// <summary>Number of grid columns covered.</summary>
    public int ColumnSpan { get; }

    public PdfVerticalMerge VerticalMerge { get; set; }

    /// <summary>The cell text; empty for an empty cell.</summary>
    public List<PdfParagraphModel> Paragraphs { get; } = [];

    /// <summary>Background colour as RRGGBB, or null.</summary>
    public string? Shading { get; set; }
}

/// <summary>A table found on a page: a grid of cells with column widths in points.</summary>
internal sealed class PdfTableModel : PdfBlock
{
    public PdfTableModel(double left, double right, double top, double bottom, List<double> columnEdges)
    {
        Left = left;
        Right = right;
        Top = top;
        Bottom = bottom;
        ColumnEdges = columnEdges;
    }

    public double Left { get; }
    public double Right { get; }
    public double Top { get; }
    public double Bottom { get; }

    /// <summary>x of every column edge, left to right (column count + 1 values).</summary>
    public List<double> ColumnEdges { get; }

    public int ColumnCount => ColumnEdges.Count - 1;

    /// <summary>Rows top to bottom; each row lists its cells left to right.</summary>
    public List<List<PdfTableCell>> Rows { get; } = [];

    /// <summary>Space between a cell edge and its text (points), used as the left and right cell margin.</summary>
    public double CellPadding { get; set; } = 5.4;

    /// <summary>True when the PDF draws a full grid (every cell boxed); false for rule-only or borderless tables.</summary>
    public bool Grid { get; init; }

    /// <summary>y of horizontal rules drawn in a rule-only table (booktabs): index of the row they sit above.</summary>
    public HashSet<int> RuleAboveRows { get; } = [];

    /// <summary>True when a rule is drawn under the last row.</summary>
    public bool RuleBelowLastRow { get; set; }

    /// <summary>All text of the table (for tests and logs).</summary>
    public string Text => string.Join(" | ", Rows.Select(r => string.Join(" ; ", r.Select(c => string.Join(" ", c.Paragraphs.Select(p => p.Text))))));
}
