// Contract file written by the lead. Method bodies are filled in by the engineer who owns each class.
// Keep the public signatures exactly as they are: other engines and the tests are written against them.

namespace ZapDocs.Converters.PdfStyle;

/// <summary>Font traits derived from a PDF font.</summary>
/// <param name="Family">Windows family to use (see <see cref="PdfTextStyle.Family"/>).</param>
/// <param name="Bold">Weight ≥ 500.</param>
/// <param name="Italic">Italic/oblique.</param>
public readonly record struct PdfFontTraits(string Family, bool Bold, bool Italic);

/// <summary>Maps PDF font names and font descriptor values to Windows fonts and weights. Pure, thread-safe.</summary>
public static partial class PdfFontClassifier
{
    // Implemented in PdfFontClassifier.cs:
    // public static PdfFontTraits Classify(string? fontName, double? fontWeight, int? flags, double? stemV, double? italicAngle);
    //
    //  fontName   : BaseFont as in the PDF, possibly with a subset tag ("MATFYV+NimbusRomNo9L-Medi").
    //  fontWeight : /FontWeight of the descriptor (100..900) or null.
    //  flags      : /Flags of the descriptor or null (bit 7 Italic = 64, bit 19 ForceBold = 262144, bit 2 Serif = 2,
    //               bit 1 FixedPitch = 1).
    //  stemV      : /StemV or null (≥ 120 strongly suggests bold for text fonts, e.g. NimbusRomNo9L-Medi = 140, -Regu = 85).
    //  italicAngle: /ItalicAngle or null (non-zero = italic/oblique).
}

/// <summary>Reads a PDF into a <see cref="PdfStyleMap"/>.</summary>
public static partial class PdfStyleExtractor
{
    // Implemented in PdfStyleExtractor.cs:
    // public static PdfStyleMap Extract(string pdfPath, CancellationToken cancellationToken);
    //   Throws the same ConversionException codes as the PDF engine for encrypted / corrupt input.
}

/// <summary>Statistics over glyph lists.</summary>
public static partial class PdfStyleStatistics
{
    // Implemented in PdfStyleStatistics.cs:
    // public static PdfTextStyle BodyStyle(IReadOnlyList<PdfStyledGlyph> glyphs);
}

/// <summary>Fixes text that PDF producers split into a base letter and a separate spacing accent.</summary>
public static partial class DiacriticComposer
{
    // Implemented in DiacriticComposer.cs:
    // public static string ComposeText(string text);
    //   Pure string fix for text that already lost positions (e.g. Word's output "ALTINTAS¸" → "ALTINTAŞ",
    //   "¸S" → "Ş", "g˘" → "ğ", "o¨" → "ö", "I˙" → "İ", "e´" → "é" …). Uses Unicode normalization (NFC) after
    //   mapping spacing accents (U+00B8 ¸, U+02D8 ˘, U+02D9 ˙, U+00A8 ¨, U+00B4 ´, U+0060 `, U+02C6 ˆ, U+02DC ˜,
    //   U+02C7 ˇ, U+00AF ¯, U+02DB ˛, U+02DA ˚) to combining marks. Only composes when the result is a single
    //   precomposed letter; otherwise leaves the text unchanged.
}

/// <summary>
/// Post-processes a DOCX that Microsoft Word produced from a PDF (PDF Reflow): restores the font family, size,
/// bold and italic of every run from the source PDF, fixes split diacritics and restores lost word gaps.
/// </summary>
public static partial class DocxStyleRestorer
{
    // Implemented in DocxStyleRestorer.cs (+ helpers):
    // public static DocxRestoreReport Restore(string docxPath, PdfStyleMap map, CancellationToken cancellationToken);
}

/// <summary>Aligns two character sequences (PDF glyph texts vs DOCX chars), tolerant of small edits and reordering.</summary>
public static partial class GlyphAligner
{
    // Implemented by the DocxStyleRestorer engineer in GlyphAligner.cs:
    // public static int[] Align(IReadOnlyList<string> pdf, IReadOnlyList<string> docx);
    //   Returns, for every docx index, the matched pdf index or -1. Comparison is on normalized text
    //   (NFKC, DiacriticComposer, case-sensitive). Monotonic anchor chain first, then a second pass that places
    //   unmatched docx segments of ≥ 4 chars anywhere in the pdf. Must run in roughly O(n log n) + bounded DP for
    //   documents of 200k chars.
}

/// <summary>One visible DOCX character with its EFFECTIVE style (direct formatting + style chain + docDefaults + theme fonts).</summary>
/// <param name="Text">One char (surrogate pairs kept together). Never whitespace.</param>
/// <param name="Style">Effective family (theme fonts resolved via theme1.xml), size, bold, italic.</param>
/// <param name="VertAlign">0 baseline, 1 superscript, -1 subscript.</param>
/// <param name="Part">"document", "header1", "footer2", "footnotes" …</param>
/// <param name="InTextBox">Inside w:txbxContent.</param>
public readonly record struct DocxStyledChar(string Text, PdfTextStyle Style, int VertAlign, string Part, bool InTextBox);

/// <summary>Reads effective character styles from a DOCX (read-only). Skips mc:Fallback copies and m:oMath.</summary>
public static partial class DocxStyleInspector
{
    // Implemented by the DocxStyleRestorer engineer in DocxStyleInspector.cs:
    // public static IReadOnlyList<DocxStyledChar> Read(string docxPath);
}

/// <summary>What <see cref="DocxStyleRestorer"/> changed. Used for logging and tests.</summary>
/// <param name="TotalChars">Non-whitespace characters in the DOCX text runs that were considered.</param>
/// <param name="MatchedChars">Of those, characters aligned to a PDF glyph.</param>
/// <param name="RunsChanged">Runs whose properties were changed (after splitting).</param>
/// <param name="DiacriticsFixed">Base letter + spacing accent pairs merged.</param>
/// <param name="SpacesInserted">Word gaps restored.</param>
public sealed record DocxRestoreReport(int TotalChars, int MatchedChars, int RunsChanged, int DiacriticsFixed, int SpacesInserted)
{
    public double MatchRatio => TotalChars == 0 ? 1 : (double)MatchedChars / TotalChars;
}
