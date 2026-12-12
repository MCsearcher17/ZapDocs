using System.Globalization;
using System.Text;
using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Tests;

/// <summary>Shared helpers for the PDF to DOCX fidelity tests (docs/FIDELITY.md).</summary>
public static class FidelityAssert
{
    public const string TimesNewRoman = "Times New Roman";
    public const string Arial = "Arial";
    public const string CambriaMath = "Cambria Math";

    /// <summary>
    /// Every occurrence of <paramref name="phrase"/> in a sequence of texts, ignoring whitespace in the phrase and in
    /// the texts. Each occurrence is returned as the inclusive range of element indexes it spans, in reading order.
    /// </summary>
    public static IReadOnlyList<(int First, int Last)> Occurrences(IReadOnlyList<string> texts, string phrase)
    {
        var found = new List<(int First, int Last)>();
        var needle = new string(phrase.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (needle.Length == 0)
            return found;

        var haystack = new StringBuilder();
        var owner = new List<int>();
        for (var i = 0; i < texts.Count; i++)
        {
            foreach (var ch in texts[i])
            {
                if (char.IsWhiteSpace(ch))
                    continue;
                haystack.Append(ch);
                owner.Add(i);
            }
        }

        var text = haystack.ToString();
        var position = text.IndexOf(needle, StringComparison.Ordinal);
        while (position >= 0)
        {
            found.Add((owner[position], owner[position + needle.Length - 1]));
            position = text.IndexOf(needle, position + 1, StringComparison.Ordinal);
        }
        return found;
    }

    /// <summary>All occurrences of a phrase in the PDF glyphs, each as the glyphs it covers.</summary>
    public static List<List<PdfStyledGlyph>> PdfPhrases(PdfStyleMap map, string phrase)
    {
        var glyphs = map.Glyphs;
        var ranges = Occurrences(glyphs.Select(g => g.Text).ToList(), phrase);
        return ranges.Select(r => Take(glyphs, r)).ToList();
    }

    /// <summary>The glyphs of one occurrence (0 = first in reading order) of a phrase in the PDF.</summary>
    public static List<PdfStyledGlyph> PdfPhrase(PdfStyleMap map, string phrase, int occurrence = 0)
    {
        var all = PdfPhrases(map, phrase);
        Assert.True(all.Count > occurrence,
            $"'{phrase}' (occurrence {occurrence}) was not found in the PDF glyphs; occurrences found: {all.Count}.");
        return all[occurrence];
    }

    /// <summary>The DOCX characters of one occurrence (0 = first) of a phrase, ignoring whitespace.</summary>
    public static List<DocxStyledChar> DocxPhrase(IReadOnlyList<DocxStyledChar> chars, string phrase, int occurrence = 0)
    {
        var ranges = Occurrences(chars.Select(c => c.Text).ToList(), phrase);
        Assert.True(ranges.Count > occurrence,
            $"'{phrase}' (occurrence {occurrence}) was not found in the DOCX text; occurrences found: {ranges.Count}.");
        return Take(chars, ranges[occurrence]);
    }

    /// <summary>Every character of the list must have a style that satisfies <paramref name="expected"/>.</summary>
    public static void AssertStyles<T>(
        string what,
        IReadOnlyList<T> items,
        Func<T, PdfTextStyle> style,
        Func<PdfTextStyle, bool> expected,
        string expectation)
    {
        Assert.True(items.Count > 0, $"{what}: no characters were found to check.");
        var actual = items.Select(style).ToList();
        var wrong = actual.Count(s => !expected(s));
        Assert.True(wrong == 0,
            $"{what}: expected {expectation} on all {actual.Count} characters, but {wrong} differ. Actual: {DescribeStyles(actual)}.");
    }

    /// <summary>At least <paramref name="minShare"/> of the styles must satisfy <paramref name="expected"/>.</summary>
    public static void AssertShare(
        string what,
        IReadOnlyList<PdfTextStyle> styles,
        Func<PdfTextStyle, bool> expected,
        double minShare,
        string expectation)
    {
        Assert.True(styles.Count > 0, $"{what}: no characters were found to check.");
        var ok = styles.Count(expected);
        var share = (double)ok / styles.Count;
        Assert.True(share >= minShare,
            $"{what}: only {ok} of {styles.Count} characters ({share.ToString("P1", CultureInfo.InvariantCulture)}) are {expectation}; "
            + $"at least {minShare.ToString("P0", CultureInfo.InvariantCulture)} is required. Actual: {DescribeStyles(styles)}.");
    }

    /// <summary>Every character must have the given w:vertAlign value (0 baseline, 1 superscript, -1 subscript).</summary>
    public static void AssertVertAlign(string what, IReadOnlyList<DocxStyledChar> chars, int expected)
    {
        Assert.True(chars.Count > 0, $"{what}: no characters were found to check.");
        Assert.True(chars.All(c => c.VertAlign == expected),
            $"{what}: expected vertAlign {expected} on all {chars.Count} characters, got [{string.Join(", ", chars.Select(c => c.VertAlign))}].");
    }

    /// <summary>One line describing a style, with the half-point size Word stores.</summary>
    public static string Describe(PdfTextStyle style) =>
        $"{style.Family}, {style.SizePt.ToString("0.##", CultureInfo.InvariantCulture)} pt (w:sz {style.HalfPoints}), "
        + $"{(style.Bold ? "bold" : "not bold")}, {(style.Italic ? "italic" : "not italic")}";

    /// <summary>Distinct styles with their character counts, most common first.</summary>
    public static string DescribeStyles(IEnumerable<PdfTextStyle> styles) =>
        string.Join("; ", styles.GroupBy(Describe)
            .OrderByDescending(g => g.Count())
            .Take(8)
            .Select(g => $"{g.Key} x{g.Count()}"));

    /// <summary>
    /// The style expectations of latex-sample.pdf after a conversion (built-in or Word engine). The serif version
    /// uses Times New Roman with a 17 pt title (w:sz 34); the sans version uses Arial with a 16.5 pt title (w:sz 33).
    /// </summary>
    public static void AssertLatexSampleDocx(string docxPath, string family, int titleHalfPoints, double headingPt)
    {
        var chars = DocxStyleInspector.Read(docxPath);
        var text = TestHelpers.ReadDocxText(docxPath);

        var title = DocxPhrase(chars, "Adjustable Linear DC Power Supply");
        AssertStyles("title", title, c => c.Style,
            s => s.Family == family && s.Bold && s.HalfPoints == titleHalfPoints,
            $"{family}, bold, w:sz {titleHalfPoints}");

        var heading = DocxPhrase(chars, "Objective");
        AssertStyles("heading '1. Objective'", heading, c => c.Style,
            s => s.Family == family && s.Bold && Math.Abs(s.SizePt - headingPt) <= 0.5,
            $"{family}, bold, about {headingPt.ToString(CultureInfo.InvariantCulture)} pt");

        var label = DocxPhrase(chars, "Input:");
        AssertStyles("label 'S1. Input:'", label, c => c.Style,
            s => s.Family == family && s.Bold, $"{family}, bold");

        var body = DocxPhrase(chars, "simulate");
        AssertStyles("body 'simulate'", body, c => c.Style,
            s => s.Family == family && !s.Bold, $"{family}, not bold");

        var textStyles = chars.Select(c => c.Style).Where(s => s.Family != CambriaMath).ToList();
        AssertShare("document characters", textStyles, s => s.Family == family, 0.95,
            $"{family} (Cambria Math formula glyphs excluded)");

        Assert.True(text.Contains("ALTINTAŞ", StringComparison.Ordinal),
            "The DOCX text should contain the composed name 'ALTINTAŞ' (S + cedilla merged).");
        Assert.False(text.Contains("ALTINTAS¸", StringComparison.Ordinal),
            "The DOCX text should not keep the split 'S' + spacing cedilla from the PDF.");
        Assert.True(text.Contains("230 V", StringComparison.Ordinal),
            "The DOCX text should keep the thin-space gap as a real space: '230 V rms'.");

        AssertVertAlign("subscript 'max' of V_max", DocxPhrase(chars, "max"), -1);
    }

    private static List<T> Take<T>(IReadOnlyList<T> items, (int First, int Last) range) =>
        items.Skip(range.First).Take(range.Last - range.First + 1).ToList();
}
