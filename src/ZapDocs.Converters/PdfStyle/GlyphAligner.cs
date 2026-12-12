using System.Text;

namespace ZapDocs.Converters.PdfStyle;

public static partial class GlyphAligner
{
    /// <summary>
    /// Aligns the PDF glyph texts with the DOCX character texts. Returns, for every DOCX index, the matched PDF index
    /// or -1. Comparison is on normalized text (NFKC after <see cref="DiacriticComposer.ComposeText"/>, case-sensitive).
    /// Deterministic; roughly O(n log n) plus bounded dynamic programming between anchors.
    /// </summary>
    /// <param name="pdf">Texts of the PDF glyphs in reading order.</param>
    /// <param name="docx">Texts of the DOCX characters in document order.</param>
    public static int[] Align(IReadOnlyList<string> pdf, IReadOnlyList<string> docx) =>
        Align(pdf, docx, null, CancellationToken.None);

    /// <summary>
    /// Same as <see cref="Align(IReadOnlyList{string}, IReadOnlyList{string})"/>, with segment boundaries and
    /// cancellation. <paramref name="segmentIds"/> gives every DOCX item a segment number (equal numbers are
    /// contiguous, e.g. one number per paragraph or text box); unmatched items are re-searched per segment, so text
    /// boxes that Word placed in a different order than the PDF still find their glyphs.
    /// </summary>
    /// <param name="pdf">Texts of the PDF glyphs in reading order.</param>
    /// <param name="docx">Texts of the DOCX characters in document order.</param>
    /// <param name="segmentIds">One segment number per DOCX item, or null for a single segment.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static int[] Align(
        IReadOnlyList<string> pdf,
        IReadOnlyList<string> docx,
        IReadOnlyList<int>? segmentIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        ArgumentNullException.ThrowIfNull(docx);
        if (segmentIds != null && segmentIds.Count != docx.Count)
            throw new ArgumentException("segmentIds must have one entry per DOCX item.", nameof(segmentIds));

        var empty = new int[docx.Count];
        Array.Fill(empty, -1);
        if (docx.Count == 0 || pdf.Count == 0)
            return empty;

        return new AlignEngine(pdf, docx, segmentIds, cancellationToken).Run();
    }

    private static readonly char[] SpacingAccents = "\u00B8\u02D8\u02D9\u00A8\u00B4`\u02C6\u02DC\u02C7\u00AF\u02DB\u02DA".ToCharArray();

    /// <summary>Normal form used for comparing glyph and character texts.</summary>
    internal static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        if (text.Length == 1 && text[0] < 0x80)
            return text;

        var composed = DiacriticComposer.ComposeText(text);
        // NFKC would turn a leftover spacing accent into "space + combining mark"; keep those as they are.
        if (composed.IndexOfAny(SpacingAccents) >= 0)
            return composed;
        try
        {
            return composed.Normalize(NormalizationForm.FormKC);
        }
        catch (ArgumentException)
        {
            return composed; // lone surrogates
        }
    }
}
