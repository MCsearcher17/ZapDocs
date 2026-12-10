using System.Text;
using ZapDocs.Converters.BuiltIn;
using ZapDocs.Core;

namespace ZapDocs.Tests;

public class BuiltInDocxToTxtTests
{
    [Fact]
    public async Task Sample_docx_becomes_utf8_text_with_bom_and_turkish_characters()
    {
        using var dir = new TempDir();
        var output = dir.Combine("sample.txt");
        var converter = new DocxToTxtConverter();

        await converter.ConvertAsync(Samples.Path("sample.docx"), output, null, CancellationToken.None);

        Assert.True(File.Exists(output), "The output text file should exist.");
        var bytes = File.ReadAllBytes(output);
        Assert.True(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "The output should start with a UTF-8 byte order mark (EF BB BF).");

        var text = File.ReadAllText(output, Encoding.UTF8);
        Assert.Contains("çğıİöşü", text);
        Assert.Contains("Birinci madde", text);
        Assert.Contains("Adım bir", text);
        Assert.Contains("Ayşe\tİzmir\t92", text);
    }

    [Fact]
    public async Task Sample_docx_text_uses_CRLF_line_endings_only()
    {
        using var dir = new TempDir();
        var output = dir.Combine("sample.txt");

        await new DocxToTxtConverter().ConvertAsync(Samples.Path("sample.docx"), output, null, CancellationToken.None);

        var text = File.ReadAllText(output, Encoding.UTF8);
        Assert.Contains("\r\n", text);
        Assert.False(text.Replace("\r\n", string.Empty).Contains('\n'), "Every line feed should be preceded by a carriage return.");
    }

    [Fact]
    public async Task Empty_docx_converts_to_empty_text()
    {
        using var dir = new TempDir();
        var output = dir.Combine("empty.txt");

        await new DocxToTxtConverter().ConvertAsync(Samples.Path("empty.docx"), output, null, CancellationToken.None);

        Assert.True(File.Exists(output), "The output text file should exist.");
        var text = File.ReadAllText(output, Encoding.UTF8);
        Assert.True(text.Trim().Length <= 10, $"Expected (near) empty text, got {text.Trim().Length} characters.");
    }

    [Fact]
    public async Task Corrupt_docx_fails_with_CorruptFile()
    {
        using var dir = new TempDir();
        var output = dir.Combine("corrupt.txt");

        var ex = await Assert.ThrowsAsync<ConversionException>(() =>
            new DocxToTxtConverter().ConvertAsync(Samples.Path("corrupt.docx"), output, null, CancellationToken.None));

        Assert.Equal(ConversionErrorCode.CorruptFile, ex.Code);
        Assert.False(File.Exists(output), "No output file should be left after a failure.");
    }

    [Fact]
    public async Task No_temp_files_are_left_after_success_or_failure()
    {
        using var dir = new TempDir();
        var converter = new DocxToTxtConverter();

        await converter.ConvertAsync(Samples.Path("sample.docx"), dir.Combine("ok.txt"), null, CancellationToken.None);
        Assert.Empty(Directory.GetFiles(dir.Root, "*.tmp"));

        await Assert.ThrowsAsync<ConversionException>(() =>
            converter.ConvertAsync(Samples.Path("corrupt.docx"), dir.Combine("bad.txt"), null, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(dir.Root, "*.tmp"));
    }
}
