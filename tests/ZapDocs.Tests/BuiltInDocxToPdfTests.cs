using System.Text;
using ZapDocs.Converters.BuiltIn;

namespace ZapDocs.Tests;

public class BuiltInDocxToPdfTests
{
    [Fact]
    public async Task Sample_docx_becomes_a_readable_pdf_with_turkish_text()
    {
        using var dir = new TempDir();
        var output = dir.Combine("sample.pdf");

        await new DocxToPdfConverter().ConvertAsync(Samples.Path("sample.docx"), output, null, CancellationToken.None);

        Assert.True(File.Exists(output), "The PDF output should exist.");
        var header = Encoding.ASCII.GetString(File.ReadAllBytes(output), 0, 5);
        Assert.Equal("%PDF-", header);

        var pages = TestHelpers.ReadPdfPages(output);
        Assert.True(pages.Count >= 2, $"Expected at least 2 pages, got {pages.Count}.");

        var text = TestHelpers.ReadPdfText(output);
        Assert.Contains("ZapDocs", text);
        Assert.Contains("ş", text);
        Assert.Contains("ğ", text);
        Assert.Contains("ı", text);
        Assert.Contains("İ", text);
        Assert.Contains("Ayşe", text);
    }

    [Fact]
    public async Task Empty_docx_becomes_a_pdf()
    {
        using var dir = new TempDir();
        var output = dir.Combine("empty.pdf");

        await new DocxToPdfConverter().ConvertAsync(Samples.Path("empty.docx"), output, null, CancellationToken.None);

        Assert.True(File.Exists(output), "The PDF output should exist.");
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(File.ReadAllBytes(output), 0, 5));
    }

    [Fact]
    public async Task Cancelled_conversion_throws_and_leaves_no_output()
    {
        using var dir = new TempDir();
        var output = dir.Combine("cancelled.pdf");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DocxToPdfConverter().ConvertAsync(Samples.Path("sample.docx"), output, null, cts.Token));

        Assert.False(File.Exists(output), "No output file should be left after cancellation.");
    }
}
