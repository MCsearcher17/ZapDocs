using ZapDocs.Converters.BuiltIn.DocxPdf;
using ZapDocs.Core;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>
/// Built-in DOCX → PDF engine: pure .NET layout (paragraphs, lists, tables, JPEG/PNG pictures) with embedded
/// TrueType fonts from the Windows fonts folder, so Turkish and other Unicode text renders and can be copied.
/// </summary>
public sealed class DocxToPdfConverter : IConverter
{
    private static readonly string[] Inputs = [".docx"];

    public string Id => "docx-pdf-builtin";
    public string EngineName => "ZapDocs";
    public EngineKind Engine => EngineKind.BuiltIn;
    public string TargetFormat => Formats.Pdf;
    public IReadOnlyList<string> InputExtensions => Inputs;
    public string OutputExtension => ".pdf";
    public int Priority => 10;

    /// <summary>True when at least one usable TrueType font is installed in the Windows fonts folder.</summary>
    public bool IsAvailable() => FontLocator.Find() is not null;

    public Task ConvertAsync(string inputPath, string outputPath, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() =>
        {
            var fonts = FontLocator.Find()
                ?? throw new ConversionException(ConversionErrorCode.EngineFailed, "No usable TrueType font was found in the Windows fonts folder.");
            var model = DocxReader.Read(inputPath, cancellationToken);
            var renderer = new DocxPdfRenderer(model, fonts);
            DocxOutput.WriteAtomic(outputPath, tmp => renderer.Render(tmp, progress, cancellationToken));
        }, cancellationToken);
    }
}
