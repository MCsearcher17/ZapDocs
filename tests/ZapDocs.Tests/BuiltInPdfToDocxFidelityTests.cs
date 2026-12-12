using ZapDocs.Converters.BuiltIn;

namespace ZapDocs.Tests;

/// <summary>The built-in PDF to DOCX engine must keep the LaTeX fonts, bold, sizes and symbols (docs/FIDELITY.md).</summary>
public class BuiltInPdfToDocxFidelityTests
{
    [Fact]
    public async Task Latex_serif_sample_keeps_times_new_roman_bold_headings_gaps_and_subscripts()
    {
        using var dir = new TempDir();
        var output = dir.Combine("latex-serif.docx");

        await new PdfToDocxConverter().ConvertAsync(Samples.Path("latex-sample.pdf"), output, null, CancellationToken.None);

        Assert.True(File.Exists(output), "The DOCX output should exist.");
        FidelityAssert.AssertLatexSampleDocx(output, FidelityAssert.TimesNewRoman, titleHalfPoints: 34, headingPt: 14.5);
    }

    [Fact]
    public async Task Latex_sans_sample_keeps_arial_bold_headings_gaps_and_subscripts()
    {
        using var dir = new TempDir();
        var output = dir.Combine("latex-sans.docx");

        await new PdfToDocxConverter().ConvertAsync(Samples.Path("latex-sans.pdf"), output, null, CancellationToken.None);

        Assert.True(File.Exists(output), "The DOCX output should exist.");
        // NimbusSanL-Bold is 16.35 pt (title) and 13.63 pt (headings); the half-point sizes are 33 and 27.
        FidelityAssert.AssertLatexSampleDocx(output, FidelityAssert.Arial, titleHalfPoints: 33, headingPt: 13.5);
    }
}
