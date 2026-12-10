using ZapDocs.Core;

namespace ZapDocs.Tests;

public class FormatsTests
{
    [Theory]
    [InlineData("PDF", ".pdf")]
    [InlineData(".pdf", ".pdf")]
    [InlineData(@"C:\a\b.PDF", ".pdf")]
    [InlineData("docx", ".docx")]
    public void NormalizeExtension_returns_lower_case_extension_with_dot(string input, string expected)
    {
        Assert.Equal(expected, Formats.NormalizeExtension(input));
    }

    [Theory]
    [InlineData("report.pdf")]
    [InlineData("report.docx")]
    [InlineData("legacy.doc")]
    [InlineData("SCAN.PDF")]
    public void IsSupportedInput_accepts_pdf_docx_and_doc(string path)
    {
        Assert.True(Formats.IsSupportedInput(path), $"'{path}' should be a supported input");
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("chart.png")]
    public void IsSupportedInput_rejects_other_formats(string path)
    {
        Assert.False(Formats.IsSupportedInput(path), $"'{path}' should not be a supported input");
    }
}
