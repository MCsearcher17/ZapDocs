using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Tests;

/// <summary>
/// Font name, descriptor and font-file signals to a Windows family, bold and italic (docs/FIDELITY.md rules 1-3).
/// A null <c>family</c> means the row does not pin the family; only the weight and slant are checked.
/// </summary>
public class PdfFontClassifierTests
{
    [Theory]
    // Rule 2: LaTeX Type 1 fonts carry no FontWeight; the -Medi suffix and StemV 140 are the bold signals.
    [InlineData("MATFYV+NimbusRomNo9L-Medi", null, 4, 140.0, null, "Times New Roman", true, false)]
    [InlineData("MATFYV+NimbusRomNo9L-Regu", null, 4, 85.0, null, "Times New Roman", false, false)]
    // Rule 3: ItalicAngle -15 on a text font is italic even without an "Ital" name.
    [InlineData("NimbusRomNo9L-ReguItal", null, 4, 85.0, -15.0, "Times New Roman", false, true)]
    // Rule 1: Nimbus Sans and Helvetica families map to Arial.
    [InlineData("NimbusSanL-Bold", null, null, null, null, "Arial", true, false)]
    [InlineData("ArialMT", null, null, null, null, "Arial", false, false)]
    [InlineData("Helvetica-Oblique", null, null, null, null, "Arial", false, true)]
    [InlineData("Arial,BoldItalic", null, null, null, null, "Arial", true, true)]
    // Rule 1 and 2: Times New Roman names keep bold and italic together.
    [InlineData("TimesNewRomanPS-BoldItalicMT", null, null, null, null, "Times New Roman", true, true)]
    [InlineData("TeXGyreTermes-Bold", null, null, null, null, "Times New Roman", true, false)]
    [InlineData("LiberationSerif-Italic", null, null, null, null, "Times New Roman", false, true)]
    // Rule 2: "Light" is not bold; the family stays Calibri.
    [InlineData("Calibri-Light", null, null, null, null, "Calibri", false, false)]
    // Rule 2: Semibold counts as bold. The family is not pinned because the Windows spelling of Segoe UI is not fixed here.
    [InlineData("SegoeUI-Semibold", null, null, null, null, null, true, false)]
    // Rule 1: Courier and Nimbus Mono map to Courier New.
    [InlineData("NimbusMonL-Regu", null, null, null, null, "Courier New", false, false)]
    // Rule 1: symbol/math fonts map to Cambria Math and their StemV says nothing about weight.
    [InlineData("CMSY10", null, null, null, null, "Cambria Math", false, false)]
    [InlineData("LGTZLE+CMSY10", null, null, 140.0, null, "Cambria Math", false, false)]
    // Unknown names: the weight, flags and StemV signals decide the weight; the family is not pinned here.
    [InlineData("MysteryFont-Plain", 700.0, null, null, null, null, true, false)]
    [InlineData("MysteryFont-Plain", null, 262144, null, null, null, true, false)]
    [InlineData("MysteryFont-Plain", null, null, 140.0, null, null, true, false)]
    // A name that states a regular weight wins over the weak StemV hint (FontWeight/ForceBold still win).
    [InlineData("MysteryFont-Regu", null, null, 140.0, null, null, false, false)]
    [InlineData("MysteryFont-Regu", 700.0, null, null, null, null, true, false)]
    [InlineData("MysteryFont-Plain", null, 64, null, null, null, false, true)]
    public void Classify_maps_name_and_descriptor_to_family_bold_and_italic(
        string fontName,
        double? fontWeight,
        int? flags,
        double? stemV,
        double? italicAngle,
        string? expectedFamily,
        bool expectedBold,
        bool expectedItalic)
    {
        var actual = PdfFontClassifier.Classify(fontName, fontWeight, flags, stemV, italicAngle);

        Assert.True(expectedFamily is null || string.Equals(actual.Family, expectedFamily, StringComparison.Ordinal),
            $"{fontName}: expected family '{expectedFamily}', got '{actual.Family}' (bold {actual.Bold}, italic {actual.Italic}).");
        Assert.True(actual.Bold == expectedBold,
            $"{fontName}: expected bold {expectedBold}, got bold {actual.Bold} (family '{actual.Family}', italic {actual.Italic}).");
        Assert.True(actual.Italic == expectedItalic,
            $"{fontName}: expected italic {expectedItalic}, got italic {actual.Italic} (family '{actual.Family}', bold {actual.Bold}).");
    }
}
