using System.Runtime.Versioning;
using ZapDocs.Core;

namespace ZapDocs.Converters.Word;

/// <summary>Converts DOCX/DOC to PDF using Word (ExportAsFixedFormat).</summary>
[SupportedOSPlatform("windows")]
public sealed class WordDocxToPdfConverter : IBatchAwareConverter
{
    /// <inheritdoc />
    public string Id => "docx-pdf-word";

    /// <inheritdoc />
    public string EngineName => "Microsoft Word";

    /// <inheritdoc />
    public EngineKind Engine => EngineKind.Word;

    /// <inheritdoc />
    public string TargetFormat => Formats.Pdf;

    /// <inheritdoc />
    public IReadOnlyList<string> InputExtensions { get; } = [".docx", ".doc"];

    /// <inheritdoc />
    public string OutputExtension => ".pdf";

    /// <inheritdoc />
    public int Priority => 100;

    /// <inheritdoc />
    public bool IsAvailable() => WordDetector.IsInstalled();

    /// <inheritdoc />
    public Task BeginBatchAsync(CancellationToken cancellationToken) =>
        WordHost.Instance.BeginBatchAsync(cancellationToken);

    /// <inheritdoc />
    public Task EndBatchAsync() => WordHost.Instance.EndBatchAsync();

    /// <inheritdoc />
    public Task ConvertAsync(string inputPath, string outputPath, IProgress<double>? progress, CancellationToken cancellationToken) =>
        WordConversion.RunAsync(inputPath, outputPath, progress, cancellationToken,
            TimeSpan.FromSeconds(300), false, Save);

    private static void Save(dynamic doc, string tempPath)
    {
        // ExportAsFixedFormat(OutputFileName, ExportFormat, OpenAfterExport, OptimizeFor, Range, From, To, Item,
        //   IncludeDocProps, KeepIRM, CreateBookmarks, DocStructureTags, BitmapMissingFonts, UseISO19005_1)
        doc.ExportAsFixedFormat(
            tempPath,
            17,     // wdExportFormatPDF
            false,  // OpenAfterExport
            0,      // wdExportOptimizeForPrint
            0,      // wdExportAllDocument
            1,      // From (ignored)
            1,      // To (ignored)
            0,      // wdExportDocumentContent
            true,   // IncludeDocProps
            true,   // KeepIRM
            1,      // wdExportCreateHeadingBookmarks
            true,   // DocStructureTags
            true,   // BitmapMissingFonts
            false); // UseISO19005_1
    }
}
