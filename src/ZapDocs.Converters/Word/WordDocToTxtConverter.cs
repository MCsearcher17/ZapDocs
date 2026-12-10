using System.Runtime.Versioning;
using ZapDocs.Core;

namespace ZapDocs.Converters.Word;

/// <summary>Converts legacy DOC to plain UTF-8 TXT using Word.</summary>
[SupportedOSPlatform("windows")]
public sealed class WordDocToTxtConverter : IBatchAwareConverter
{
    /// <inheritdoc />
    public string Id => "doc-txt-word";

    /// <inheritdoc />
    public string EngineName => "Microsoft Word";

    /// <inheritdoc />
    public EngineKind Engine => EngineKind.Word;

    /// <inheritdoc />
    public string TargetFormat => Formats.Txt;

    /// <inheritdoc />
    public IReadOnlyList<string> InputExtensions { get; } = [".doc"];

    /// <inheritdoc />
    public string OutputExtension => ".txt";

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
            TimeSpan.FromSeconds(120), false, Save);

    private static void Save(dynamic doc, string tempPath)
    {
        // SaveAs2(FileName, FileFormat, LockComments, Password, AddToRecentFiles, WritePassword,
        //   ReadOnlyRecommended, EmbedTrueTypeFonts, SaveNativePictureFormat, SaveFormsData, SaveAsAOCELetter, Encoding)
        // wdFormatText (2) with Encoding 65001 (UTF-8) keeps Turkish characters intact.
        doc.SaveAs2(
            tempPath,
            2,
            Type.Missing,
            Type.Missing,
            false,
            Type.Missing,
            Type.Missing,
            Type.Missing,
            Type.Missing,
            Type.Missing,
            Type.Missing,
            65001);
    }
}
