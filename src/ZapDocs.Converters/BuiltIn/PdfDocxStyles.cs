using DocumentFormat.OpenXml.Wordprocessing;
using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Builds styles.xml: Normal = the PDF body style, Heading 1–3 for navigation (outline level).</summary>
internal static class PdfDocxStyles
{
    private static readonly double[] DefaultHeadingPoints = [20, 16, 13];

    /// <summary>
    /// Creates the style sheet. <paramref name="headingSizes"/> holds the typical PDF size of each heading level
    /// in points (0 = none found, the default 20/16/13 pt is used); runs still carry their own explicit size.
    /// </summary>
    public static Styles Build(PdfTextStyle body, double[] headingSizes)
    {
        var family = string.IsNullOrEmpty(body.Family) ? "Times New Roman" : body.Family;
        var bodyHalf = Math.Max(2, body.HalfPoints > 0 ? body.HalfPoints : 22).ToString(System.Globalization.CultureInfo.InvariantCulture);

        var styles = new Styles(
            new DocDefaults(
                new RunPropertiesDefault(
                    new RunPropertiesBaseStyle(
                        Fonts(family),
                        new FontSize { Val = bodyHalf },
                        new FontSizeComplexScript { Val = bodyHalf })),
                new ParagraphPropertiesDefault(
                    new ParagraphPropertiesBaseStyle(
                        new SpacingBetweenLines { After = "120", Line = "259", LineRule = LineSpacingRuleValues.Auto }))));

        styles.Append(new Style(
            new StyleName { Val = "Normal" },
            new PrimaryStyle(),
            new StyleRunProperties(
                Fonts(family),
                new FontSize { Val = bodyHalf },
                new FontSizeComplexScript { Val = bodyHalf }))
        {
            Type = StyleValues.Paragraph,
            StyleId = "Normal",
            Default = true,
        });

        for (var level = 0; level < 3; level++)
        {
            var points = level < headingSizes.Length && headingSizes[level] > 0 ? headingSizes[level] : DefaultHeadingPoints[level];
            var half = ((int)Math.Round(points * 2, MidpointRounding.AwayFromZero)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            styles.Append(HeadingStyle("Heading" + (level + 1), "heading " + (level + 1), level, half, level == 0 ? "240" : "200"));
        }

        return styles;
    }

    private static RunFonts Fonts(string family) =>
        new() { Ascii = family, HighAnsi = family, EastAsia = family, ComplexScript = family };

    private static Style HeadingStyle(string id, string name, int outlineLevel, string halfPoints, string spaceBefore) =>
        new(
            new StyleName { Val = name },
            new BasedOn { Val = "Normal" },
            new NextParagraphStyle { Val = "Normal" },
            new UIPriority { Val = 9 },
            new PrimaryStyle(),
            new StyleParagraphProperties(
                new KeepNext(),
                new KeepLines(),
                new SpacingBetweenLines { Before = spaceBefore, After = "80" },
                new OutlineLevel { Val = outlineLevel }),
            new StyleRunProperties(
                new Bold(),
                new BoldComplexScript(),
                new FontSize { Val = halfPoints },
                new FontSizeComplexScript { Val = halfPoints }))
        {
            Type = StyleValues.Paragraph,
            StyleId = id,
        };
}
