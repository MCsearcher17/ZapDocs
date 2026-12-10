using DocumentFormat.OpenXml.Packaging;
using ZapDocs.Converters.BuiltIn;
using ZapDocs.Core;

namespace ZapDocs.Tests;

public class BuiltInPdfToDocxTests
{
    [Fact]
    public async Task Sample_pdf_becomes_docx_with_text_dehyphenated_image_and_headings()
    {
        using var dir = new TempDir();
        var output = dir.Combine("sample.docx");
        var progress = new RecordingProgress();

        await new PdfToDocxConverter().ConvertAsync(Samples.Path("sample.pdf"), output, progress, CancellationToken.None);

        Assert.True(File.Exists(output), "The DOCX output should exist.");
        using (var document = WordprocessingDocument.Open(output, false))
        {
            Assert.NotNull(document.MainDocumentPart);
        }

        var text = TestHelpers.ReadDocxText(output);
        Assert.Contains("ZapDocs PDF Örneği", text);
        Assert.Contains("çğıİöşü", text);
        Assert.Contains("ayrılanmış", text);
        Assert.Contains("İkinci sayfa metni", text);

        // sample.pdf stores its picture as an ASCII85-wrapped JPEG inside a form XObject.
        Assert.True(TestHelpers.DocxHasDrawing(output), "The DOCX should contain the ASCII85-wrapped JPEG image (drawing).");


        var styleIds = TestHelpers.ReadDocxParagraphStyleIds(output);
        Assert.True(styleIds.Any(id => id.StartsWith("Heading", StringComparison.Ordinal)),
            "At least one paragraph should use a Heading style.");
    }

    [Fact]
    public async Task Pdf_with_a_jpeg_image_becomes_docx_with_that_image()
    {
        using var dir = new TempDir();
        var output = dir.Combine("image.docx");

        // image.pdf: a line of text plus a JPEG image XObject (DCTDecode) drawn directly on the page,
        // the way most exported/scanned PDFs store pictures.
        await new PdfToDocxConverter().ConvertAsync(Samples.Path("image.pdf"), output, null, CancellationToken.None);

        Assert.Contains("Image test page", TestHelpers.ReadDocxText(output));
        Assert.True(TestHelpers.DocxHasDrawing(output), "The DOCX should contain the JPEG image (drawing).");
    }

    [Fact]
    public async Task Progress_values_stay_within_0_and_1_and_reach_at_least_0_8()
    {
        using var dir = new TempDir();
        var output = dir.Combine("progress.docx");
        var progress = new RecordingProgress();

        await new PdfToDocxConverter().ConvertAsync(Samples.Path("sample.pdf"), output, progress, CancellationToken.None);

        Assert.NotEmpty(progress.Values);
        Assert.All(progress.Values, v => Assert.InRange(v, 0.0, 1.0));
        Assert.True(progress.Values[^1] >= 0.8, $"The last progress value should be at least 0.8, got {progress.Values[^1]}.");
    }

    [Theory]
    [InlineData("scanned.pdf", ConversionErrorCode.ScannedPdfNeedsOcr)]
    [InlineData("encrypted.pdf", ConversionErrorCode.EncryptedPdf)]
    [InlineData("corrupt.pdf", ConversionErrorCode.CorruptFile)]
    public async Task Unsupported_pdfs_fail_with_the_matching_error_code(string fileName, ConversionErrorCode expected)
    {
        using var dir = new TempDir();
        var output = dir.Combine("out.docx");

        var ex = await Assert.ThrowsAsync<ConversionException>(() =>
            new PdfToDocxConverter().ConvertAsync(Samples.Path(fileName), output, null, CancellationToken.None));

        Assert.Equal(expected, ex.Code);
        Assert.False(File.Exists(output), "No output file should be left after a failure.");
    }
}
