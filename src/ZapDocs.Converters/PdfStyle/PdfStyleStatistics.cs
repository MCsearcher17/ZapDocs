namespace ZapDocs.Converters.PdfStyle;

public static partial class PdfStyleStatistics
{
    private static readonly PdfTextStyle DefaultBody = new("Times New Roman", 11, false, false);

    /// <summary>
    /// The body text style of a document: glyphs are grouped by (Family, size rounded to 0.5 pt) among the regular
    /// (not bold, not italic), non-sub/superscript glyphs, and the group with the most glyphs wins (ties: the larger
    /// size, then the family name, so the result is deterministic). When no regular glyph exists the most common
    /// style of any kind (with its bold/italic flags) is used; an empty list gives Times New Roman 11 pt. Pure and thread-safe.
    /// </summary>
    /// <param name="glyphs">Glyphs of a <see cref="PdfStyleMap"/>.</param>
    /// <returns>A style with the size rounded to 0.5 pt (never bold or italic when a regular style exists).</returns>
    public static PdfTextStyle BodyStyle(IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        if (glyphs.Count == 0)
            return DefaultBody;

        var regular = new Dictionary<(string Family, double Size), int>();
        var any = new Dictionary<(string Family, double Size, bool Bold, bool Italic), int>();
        foreach (var glyph in glyphs)
        {
            var style = glyph.Style;
            if (string.IsNullOrEmpty(style.Family) || !(style.SizePt > 0))
                continue;

            var size = RoundToHalf(style.SizePt);
            var anyKey = (style.Family, size, style.Bold, style.Italic);
            any[anyKey] = any.GetValueOrDefault(anyKey) + 1;
            if (!style.Bold && !style.Italic && glyph.Script == 0)
            {
                var key = (style.Family, size);
                regular[key] = regular.GetValueOrDefault(key) + 1;
            }
        }

        if (regular.Count > 0)
        {
            var best = regular
                .OrderByDescending(p => p.Value)
                .ThenByDescending(p => p.Key.Size)
                .ThenBy(p => p.Key.Family, StringComparer.Ordinal)
                .First()
                .Key;
            return new PdfTextStyle(best.Family, best.Size, false, false);
        }

        if (any.Count == 0)
            return DefaultBody;

        var top = any
            .OrderByDescending(p => p.Value)
            .ThenByDescending(p => p.Key.Size)
            .ThenBy(p => p.Key.Family, StringComparer.Ordinal)
            .First()
            .Key;
        return new PdfTextStyle(top.Family, top.Size, top.Bold, top.Italic);
    }

    private static double RoundToHalf(double size) => Math.Round(size * 2, MidpointRounding.AwayFromZero) / 2;
}
