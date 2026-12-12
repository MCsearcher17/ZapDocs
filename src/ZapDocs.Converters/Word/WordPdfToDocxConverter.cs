using System.Globalization;
using System.Runtime.Versioning;
using ZapDocs.Converters.PdfStyle;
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
            TimeSpan.FromSeconds(120), true, Save,
            tempDocx => RestoreStyles(inputPath, tempDocx, progress, cancellationToken));

    private static void Save(dynamic doc, string tempPath)
    {
        // wdFormatDocumentDefault (16) = .docx
        doc.SaveAs2(tempPath, 16);
    }

    /// <summary>
    /// Word's PDF Reflow loses bold/fonts/gaps/diacritics of many PDFs: reads the styles from the source PDF and
    /// restores them in Word's DOCX. Works on a copy; Word's file stays as it is when anything fails.
    /// </summary>
    private static void RestoreStyles(string pdfPath, string tempDocx, IProgress<double>? progress, CancellationToken ct)
    {
        var copy = tempDocx + ".restyle";
        try
        {
            ct.ThrowIfCancellationRequested();
            var map = PdfStyleExtractor.Extract(pdfPath, ct);
            File.Copy(tempDocx, copy, overwrite: true);
            var report = DocxStyleRestorer.Restore(copy, map, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(copy, tempDocx, overwrite: true);

            var message = string.Create(CultureInfo.InvariantCulture,
                $"Style restore: matched {report.MatchedChars}/{report.TotalChars} chars ({report.MatchRatio:P1}), runs changed {report.RunsChanged}, diacritics fixed {report.DiacriticsFixed}, spaces inserted {report.SpacesInserted}.");
            if (report.MatchRatio < 0.6)
                Log.Warn(message);
            else
                Log.Info(message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"Style restore skipped, keeping Word's output unchanged: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(copy)) File.Delete(copy); }
            catch (Exception ex) { Log.Warn($"Could not delete temp file '{copy}': {ex.Message}"); }
            progress?.Report(0.95);
        }
    }
}
