namespace ZapDocs.Converters.PdfStyle;

/// <summary>
/// The visual text style of one glyph in a PDF, already translated to what Word understands:
/// <see cref="Family"/> is a font that is installed on Windows (e.g. "Times New Roman" for NimbusRomNo9L /
/// TeX Gyre Termes / Liberation Serif), <see cref="SizePt"/> is the rendered size in points,
/// <see cref="Bold"/>/<see cref="Italic"/> come from the font name, the font descriptor (FontWeight, Flags,
/// StemV, ItalicAngle) and the font file — not from the name alone.
/// </summary>
/// <param name="Family">Windows font family to use in DOCX, e.g. "Times New Roman", "Arial", "Courier New", "Cambria Math".</param>
/// <param name="SizePt">Rendered font size in points (text matrix × font size), not rounded.</param>
/// <param name="Bold">Bold, semibold or medium weight (≥ 500), e.g. "NimbusRomNo9L-Medi".</param>
/// <param name="Italic">Italic or oblique.</param>
public readonly record struct PdfTextStyle(string Family, double SizePt, bool Bold, bool Italic)
{
    /// <summary>Size in Word half-points (w:sz), rounded to the nearest half point (10.9 pt → 22, 17.2 pt → 34).</summary>
    public int HalfPoints => (int)Math.Round(SizePt * 2, MidpointRounding.AwayFromZero);
}

/// <summary>
/// One visible character of the PDF with its style and position (PDF user space, origin bottom-left).
/// Ligatures are already expanded ("ﬁ" → two glyphs "f","i" sharing the box) and spacing diacritics drawn over or
/// next to a letter are already merged into the precomposed letter ("S" + "¸" → "Ş", "g" + "˘" → "ğ",
/// "I" + "˙" → "İ", "o" + "¨" → "ö", "c" + "¸" → "ç" …), so <see cref="Text"/> is what a reader sees.
/// </summary>
/// <param name="Text">Usually one char; a surrogate pair for non-BMP characters. Never whitespace.</param>
/// <param name="Style">Visual style.</param>
/// <param name="Page">1-based page number.</param>
/// <param name="Left">Left edge of the glyph box.</param>
/// <param name="Baseline">Baseline y.</param>
/// <param name="Width">Glyph advance width.</param>
/// <param name="GapBefore">
/// True when a reader sees a word gap before this glyph on the same line (horizontal distance to the previous
/// glyph ≥ 0.15 × font size, which also catches LaTeX thin spaces "230\,V"), or when the PDF drew an explicit space.
/// False for the first glyph of a line.
/// </param>
/// <param name="LineStart">True for the first glyph of a text line.</param>
/// <param name="Script">
/// Baseline offset relative to the surrounding line text: 0 normal, 1 superscript, -1 subscript
/// (smaller glyph clearly raised/lowered, e.g. the "max" of V_max).
/// </param>
/// <param name="InkBottom">Bottom of the drawn glyph outline; NaN when unknown. Big TeX delimiters hang below their baseline.</param>
/// <param name="InkTop">Top of the drawn glyph outline; NaN when unknown.</param>
public readonly record struct PdfStyledGlyph(
    string Text,
    PdfTextStyle Style,
    int Page,
    double Left,
    double Baseline,
    double Width,
    bool GapBefore,
    bool LineStart,
    int Script,
    double InkBottom = double.NaN,
    double InkTop = double.NaN);

/// <summary>
/// A short thin horizontal stroke or filled bar of a page (PDF user space): fraction bars, the overline of a square
/// root, underlines. Page-wide rules and table borders are included too; the math reader decides what they are.
/// </summary>
/// <param name="Page">1-based page number.</param>
/// <param name="Left">Left end.</param>
/// <param name="Right">Right end.</param>
/// <param name="Y">Vertical centre.</param>
public readonly record struct PdfHorizontalRule(int Page, double Left, double Right, double Y)
{
    public double Length => Right - Left;
}

/// <summary>All glyphs of a PDF in reading order (page by page, content order within a page).</summary>
public sealed class PdfStyleMap
{
    public PdfStyleMap(IReadOnlyList<PdfStyledGlyph> glyphs, int pageCount)
        : this(glyphs, pageCount, [])
    {
    }

    public PdfStyleMap(IReadOnlyList<PdfStyledGlyph> glyphs, int pageCount, IReadOnlyList<PdfHorizontalRule> rules)
    {
        Glyphs = glyphs;
        PageCount = pageCount;
        Rules = rules;
    }

    public IReadOnlyList<PdfStyledGlyph> Glyphs { get; }

    /// <summary>Thin horizontal rules of all pages (fraction bars, radical overlines, underlines, table rules).</summary>
    public IReadOnlyList<PdfHorizontalRule> Rules { get; }

    public int PageCount { get; }

    /// <summary>Height of each page in PDF units (1-based page number); empty when unknown.</summary>
    public IReadOnlyDictionary<int, double> PageHeights { get; set; } = new Dictionary<int, double>();

    /// <summary>
    /// The body text style: the (Family, size rounded to 0.5 pt, not bold, not italic) combination that covers most
    /// characters. Falls back to the most common style of any kind; ("Times New Roman", 11, false, false) when empty.
    /// </summary>
    public PdfTextStyle BodyStyle => PdfStyleStatistics.BodyStyle(Glyphs);
}
