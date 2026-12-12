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
    public double Top => Baseline + 0.8 * Size;

    /// <summary>Approximate bottom of the line box.</summary>
    public double Bottom => Baseline - 0.25 * Size;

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
}

/// <summary>A paragraph of the output document, in neutral form.</summary>
internal sealed class PdfParagraphModel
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

    /// <summary>True when the paragraph's line has a neighbour on the same baseline (table-like layout).</summary>
    public bool HasSibling { get; }

    public int CharCount { get; }

    /// <summary>The plain text of all runs.</summary>
    public string Text => string.Concat(Runs.Select(r => r.Text));

    public PdfParagraphStyle Style { get; set; } = PdfParagraphStyle.Normal;
    public PdfAlignment Alignment { get; set; } = PdfAlignment.Left;
}

/// <summary>An image to embed, already encoded as PNG or JPEG. Sizes are in PDF points.</summary>
internal sealed class PdfImageModel
{
    public PdfImageModel(byte[] data, bool isPng, double widthPt, double heightPt, double top)
    {
        Data = data;
        IsPng = isPng;
        WidthPt = widthPt;
        HeightPt = heightPt;
        Top = top;
    }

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
    public List<PdfParagraphModel> Paragraphs { get; } = [];

    /// <summary>Images ordered top to bottom.</summary>
    public List<PdfImageModel> Images { get; } = [];
}
