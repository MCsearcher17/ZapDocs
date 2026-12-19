using UglyToad.PdfPig;
using UglyToad.PdfPig.Exceptions;
using ZapDocs.Converters.PdfStyle;
using ZapDocs.Core;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>
/// Built-in PDF → DOCX engine (pure .NET: PdfPig for reading, Open XML SDK for writing). Works without Word.
/// It rebuilds paragraphs, headings, simple lists, tables, running headers and footers, page margins and indents,
/// basic character formatting and images; it does not reproduce the exact page layout or vector graphics, and it
/// cannot read scanned PDFs (no OCR).
/// </summary>
public sealed class PdfToDocxConverter : IConverter
{
    /// <summary>Share of the progress bar used by reading the PDF; the rest is for writing the DOCX.</summary>
    private const double AnalysisShare = 0.85;

    public string Id => "pdf-docx-builtin";
    public string EngineName => "ZapDocs";
    public EngineKind Engine => EngineKind.BuiltIn;
    public string TargetFormat => Formats.Docx;
    public IReadOnlyList<string> InputExtensions { get; } = [".pdf"];
    public string OutputExtension => ".docx";
    public int Priority => 10;

    public bool IsAvailable() => true;

    public Task ConvertAsync(string inputPath, string outputPath, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        return Task.Run(() => ConvertCore(inputPath, outputPath, progress, cancellationToken), cancellationToken);
    }

    private static void ConvertCore(string inputPath, string outputPath, IProgress<double>? progress, CancellationToken ct)
    {
        var tmp = outputPath + ".tmp";
        try
        {
            ct.ThrowIfCancellationRequested();
            var pages = ReadPages(inputPath, progress, ct, out var body);

            var headingSizes = PdfHeadingClassifier.Apply(pages, body);
            var setup = PdfDocumentLayout.Analyze(pages);

            try
            {
                PdfDocxWriter.Write(tmp, pages, body, headingSizes, setup, progress, AnalysisShare, ct);
                ct.ThrowIfCancellationRequested();
                File.Move(tmp, outputPath, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ConversionException(ConversionErrorCode.OutputWriteFailed,
                    "The output file could not be written: " + ex.Message, ex);
            }

            Log.Info($"PDF → DOCX (built-in): {pages.Count} page(s), {pages.Sum(p => p.Tables.Count())} table(s), "
                     + $"header lines {setup.Header.Count}, footer lines {setup.Footer.Count}, body font {body.Family} {body.SizePt.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} pt.");
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    private static List<PdfPageModel> ReadPages(
        string inputPath, IProgress<double>? progress, CancellationToken ct, out PdfTextStyle body)
    {
        lock (PdfPigGate.Sync)
        {
            return ReadPagesCore(inputPath, progress, ct, out body);
        }
    }

    private static List<PdfPageModel> ReadPagesCore(
        string inputPath, IProgress<double>? progress, CancellationToken ct, out PdfTextStyle body)
    {
        try
        {
            // Styled glyphs (real family, size, bold, italic, scripts, word gaps) for the whole document.
            var map = PdfStyleExtractor.Extract(inputPath, ct);
            ct.ThrowIfCancellationRequested();
            progress?.Report(AnalysisShare * 0.4);

            if (map.Glyphs.Count == 0)
            {
                using var probe = PdfDocument.Open(inputPath);
                if (probe.NumberOfPages < 1)
                    throw new ConversionException(ConversionErrorCode.CorruptFile, "The PDF file contains no pages.");
                throw new ConversionException(ConversionErrorCode.ScannedPdfNeedsOcr,
                    "This PDF contains only images (scanned). Text recognition (OCR) is not supported in v1.");
            }

            body = PdfStyleStatistics.BodyStyle(map.Glyphs);
            var byPage = map.Glyphs.GroupBy(g => g.Page).ToDictionary(g => g.Key, g => (IReadOnlyList<PdfStyledGlyph>)g.ToList());

            using var document = PdfDocument.Open(inputPath);
            var total = document.NumberOfPages;
            if (total < 1)
                throw new ConversionException(ConversionErrorCode.CorruptFile, "The PDF file contains no pages.");

            var pages = new List<PdfPageModel>(total);
            var failedPages = 0;
            for (var number = 1; number <= total; number++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var glyphs = byPage.TryGetValue(number, out var list) ? list : Array.Empty<PdfStyledGlyph>();
                    pages.Add(PdfLayoutAnalyzer.Analyze(document.GetPage(number), glyphs, body));
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not PdfDocumentEncryptedException)
                {
                    failedPages++;
                    Log.Warn($"Page {number} of '{inputPath}' could not be read: {ex.GetType().Name}: {ex.Message}");
                    pages.Add(new PdfPageModel(595, 842));
                }

                progress?.Report(AnalysisShare * (0.4 + 0.6 * number / total));
            }

            if (failedPages == total)
                throw new ConversionException(ConversionErrorCode.CorruptFile, "None of the pages in this PDF could be read.");

            return pages;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ConversionException)
        {
            throw MapReadException(ex);
        }
    }

    private static ConversionException MapReadException(Exception ex)
    {
        if (ex is PdfDocumentEncryptedException || MentionsEncryption(ex.Message))
            return new ConversionException(ConversionErrorCode.EncryptedPdf,
                "This PDF is password protected. Remove the password first and try again.", ex);

        if (ex is IOException io && ((io.HResult & 0xFFFF) is 32 or 33))
            return new ConversionException(ConversionErrorCode.FileLocked,
                "The file is in use by another program.", ex);

        return new ConversionException(ConversionErrorCode.CorruptFile,
            "The PDF file could not be read (it may be damaged or not a PDF): " + ex.Message, ex);
    }

    private static bool MentionsEncryption(string? message) =>
        message is not null
        && (message.Contains("password", StringComparison.OrdinalIgnoreCase)
            || message.Contains("encrypt", StringComparison.OrdinalIgnoreCase));

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not delete temporary file '{path}': {ex.Message}");
        }
    }
}
