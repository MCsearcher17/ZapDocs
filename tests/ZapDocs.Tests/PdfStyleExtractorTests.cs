using ZapDocs.Core;
using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Tests;

/// <summary>Glyph styles read from the LaTeX fixtures (fonts in tests/ZapDocs.Tests/Samples/*.tex).</summary>
public class PdfStyleExtractorTests
{
    private static readonly Lazy<PdfStyleMap> LatexSerif =
        new(() => PdfStyleExtractor.Extract(Samples.Path("latex-sample.pdf"), CancellationToken.None));

    private static readonly Lazy<PdfStyleMap> LatexSans =
        new(() => PdfStyleExtractor.Extract(Samples.Path("latex-sans.pdf"), CancellationToken.None));

    private static bool SizeIs(double actual, double expected) => Math.Abs(actual - expected) <= 0.2;

    [Fact]
    public void Latex_sample_has_one_page()
    {
        Assert.Equal(1, LatexSerif.Value.PageCount);
    }

    [Fact]
    public void Title_is_times_new_roman_bold_about_17_2_pt()
    {
        var title = FidelityAssert.PdfPhrase(LatexSerif.Value, "Adjustable Linear DC Power Supply");

        FidelityAssert.AssertStyles("title", title, g => g.Style,
            s => s.Family == "Times New Roman" && SizeIs(s.SizePt, 17.2) && s.Bold,
            "Times New Roman, about 17.2 pt, bold");
    }

    [Fact]
    public void Section_heading_objective_is_bold_about_14_3_pt()
    {
        var heading = FidelityAssert.PdfPhrase(LatexSerif.Value, "Objective");

        FidelityAssert.AssertStyles("heading 'Objective'", heading, g => g.Style,
            s => s.Family == "Times New Roman" && SizeIs(s.SizePt, 14.3) && s.Bold,
            "Times New Roman, about 14.3 pt, bold");
    }

    [Fact]
    public void Sub_heading_is_bold_about_12_pt()
    {
        var heading = FidelityAssert.PdfPhrase(LatexSerif.Value, "Design route and score factor");

        FidelityAssert.AssertStyles("sub-heading 'Design route and score factor'", heading, g => g.Style,
            s => s.Family == "Times New Roman" && SizeIs(s.SizePt, 12.0) && s.Bold,
            "Times New Roman, about 12 pt, bold");
    }

    [Fact]
    public void Inline_label_input_is_bold_while_the_body_is_regular()
    {
        var label = FidelityAssert.PdfPhrase(LatexSerif.Value, "Input:");

        FidelityAssert.AssertStyles("label 'Input:'", label, g => g.Style,
            s => s.Family == "Times New Roman" && s.Bold,
            "Times New Roman, bold");
    }

    [Fact]
    public void Body_word_simulate_is_regular_about_10_9_pt()
    {
        var body = FidelityAssert.PdfPhrase(LatexSerif.Value, "simulate");

        FidelityAssert.AssertStyles("body 'simulate'", body, g => g.Style,
            s => s.Family == "Times New Roman" && SizeIs(s.SizePt, 10.9) && !s.Bold && !s.Italic,
            "Times New Roman, about 10.9 pt, not bold, not italic");
    }

    [Fact]
    public void Emphasised_word_adjustable_is_italic()
    {
        // The first occurrence is the \emph{adjustable} in the objective; the later "adjustable from 1.5 V" is upright.
        var emphasis = FidelityAssert.PdfPhrase(LatexSerif.Value, "adjustable", occurrence: 0);

        FidelityAssert.AssertStyles("emphasis 'adjustable'", emphasis, g => g.Style,
            s => s.Family == "Times New Roman" && s.Italic,
            "Times New Roman, italic");
    }

    [Fact]
    public void Split_cedilla_name_is_composed_into_one_letter()
    {
        var text = string.Concat(LatexSerif.Value.Glyphs.Select(g => g.Text));

        Assert.True(text.Contains("ALTINTAŞ", StringComparison.Ordinal),
            "The glyphs should spell the name with a single composed 'S with cedilla' (U+015E).");
        Assert.DoesNotContain("¸", text);
        Assert.DoesNotContain("S¸", text);
    }

    [Fact]
    public void Thin_space_before_V_in_230_V_rms_sets_GapBefore()
    {
        // Every occurrence of "230 V rms" (the objective and specification lines) has a thin-space gap before V.
        var occurrences = FidelityAssert.PdfPhrases(LatexSerif.Value, "230Vrms");

        Assert.NotEmpty(occurrences);
        foreach (var glyphs in occurrences)
        {
            Assert.Equal("V", glyphs[3].Text);
            Assert.True(glyphs[3].GapBefore,
                $"The 'V' after '230' should have GapBefore because LaTeX draws a thin space (\\,) there; "
                + $"gap was not set for glyph at page {glyphs[3].Page}, left {glyphs[3].Left:0.00}.");
        }
    }

    [Fact]
    public void Subscript_max_glyphs_have_script_minus_one()
    {
        var max = FidelityAssert.PdfPhrase(LatexSerif.Value, "max");

        Assert.Equal(3, max.Count);
        Assert.True(max.All(g => g.Script == -1),
            $"The glyphs of the V_max subscript should have Script -1, got [{string.Join(", ", max.Select(g => g.Script))}].");
    }

    [Fact]
    public void Raised_degree_ring_stays_on_its_line_as_superscript()
    {
        // "40\,$^\circ$C": the ring is drawn 4.8 pt above the baseline in a smaller math font.
        var glyphs = LatexSerif.Value.Glyphs;
        var ringIndex = -1;
        for (var i = 1; i + 1 < glyphs.Count; i++)
        {
            if (glyphs[i].Text is "◦" or "∘" or "°" && glyphs[i - 1].Text == "0" && glyphs[i + 1].Text == "C")
            {
                ringIndex = i;
                break;
            }
        }

        Assert.True(ringIndex > 0, "The degree ring between \"40\" and \"C\" was not found in the PDF glyphs.");
        var ring = glyphs[ringIndex];
        Assert.False(ring.LineStart, "The degree ring must not start a new line.");
        Assert.Equal(1, ring.Script);
        Assert.False(glyphs[ringIndex + 1].LineStart, "The \"C\" after the ring must stay on the same line.");
        Assert.Equal(0, glyphs[ringIndex + 1].Script);
    }

    [Fact]
    public void Body_style_is_times_new_roman_11_pt_regular()
    {
        var body = LatexSerif.Value.BodyStyle;

        Assert.Equal("Times New Roman", body.Family);
        Assert.Equal(22, body.HalfPoints);
        Assert.False(body.Bold, $"The body style should not be bold; got {FidelityAssert.Describe(body)}.");
        Assert.False(body.Italic, $"The body style should not be italic; got {FidelityAssert.Describe(body)}.");
    }

    [Fact]
    public void Sans_latex_title_is_arial_bold()
    {
        var title = FidelityAssert.PdfPhrase(LatexSans.Value, "Adjustable Linear DC Power Supply");

        FidelityAssert.AssertStyles("sans title", title, g => g.Style,
            s => s.Family == "Arial" && s.Bold && SizeIs(s.SizePt, 16.35),
            "Arial, about 16.35 pt, bold");
    }

    [Theory]
    [InlineData("encrypted.pdf", ConversionErrorCode.EncryptedPdf)]
    [InlineData("corrupt.pdf", ConversionErrorCode.CorruptFile)]
    public void Unsupported_pdfs_throw_the_same_error_codes_as_the_pdf_engine(string fileName, ConversionErrorCode expected)
    {
        var ex = Assert.Throws<ConversionException>(() =>
        {
            PdfStyleExtractor.Extract(Samples.Path(fileName), CancellationToken.None);
        });

        Assert.Equal(expected, ex.Code);
    }
}
