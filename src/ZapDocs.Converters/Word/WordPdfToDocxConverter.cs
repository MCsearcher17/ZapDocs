using System.Runtime.Versioning;
using ZapDocs.Core;

namespace ZapDocs.Converters.Word;

/// <summary>Converts PDF to DOCX using Word (PDF Reflow).</summary>
[SupportedOSPlatform("windows")]
public sealed class WordPdfToDocxConverter : IBatchAwareConverter
{
    /// <inheritdoc />
    public string Id => "pdf-docx-word";

    /// <inheritdoc />
    public string EngineName => "Microsoft Word";

    /// <inheritdoc />
    public EngineKind Engine => EngineKind.Word;

    /// <inheritdoc />
    public string TargetFormat => Formats.Docx;

    /// <inheritdoc />
    public IReadOnlyList<string> InputExtensions { get; } = [".pdf"];

    /// <inheritdoc />
    public string OutputExtension => ".docx";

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
            TimeSpan.FromSeconds(120), true, Save);

    private static void Save(dynamic doc, string tempPath)
    {
        // wdFormatDocumentDefault (16) = .docx
        doc.SaveAs2(tempPath, 16);
    }
}
