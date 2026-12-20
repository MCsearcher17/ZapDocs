using ZapDocs.Converters;
using ZapDocs.Converters.Word;
using ZapDocs.Core;

namespace ZapDocs.Tests;

/// <summary>Word tests run one at a time because they share a single Word instance.</summary>
[CollectionDefinition("Word", DisableParallelization = true)]
public sealed class WordCollection
{
}

[Collection("Word")]
public class WordEngineTests
{
    /// <summary>Longer than the engine's own watchdogs (90 s start + 120/300 s per file), so those fire first.</summary>
    private static readonly TimeSpan WordTimeout = TimeSpan.FromMinutes(7);

    [WordFact]
    public async Task Word_converts_sample_pdf_to_docx()
    {
        using var dir = new TempDir();
        var output = dir.Combine("sample.docx");

        await TestSetup.WithTimeout(
            new WordPdfToDocxConverter().ConvertAsync(Samples.Path("sample.pdf"), output, null, CancellationToken.None),
            WordTimeout, "Word PDF → DOCX");

        Assert.True(File.Exists(output), "The DOCX output should exist.");
        Assert.Contains("Türkçe", TestHelpers.ReadDocxText(output));
    }

    [WordFact]
    public async Task Word_converts_sample_docx_to_pdf_readable_by_pdfpig()
    {
        using var dir = new TempDir();
        var output = dir.Combine("sample.pdf");

        await TestSetup.WithTimeout(
            new WordDocxToPdfConverter().ConvertAsync(Samples.Path("sample.docx"), output, null, CancellationToken.None),
            WordTimeout, "Word DOCX → PDF");

        Assert.True(File.Exists(output), "The PDF output should exist.");
        Assert.Contains("Ayşe", TestHelpers.ReadPdfText(output));
    }

    [WordFact]
    public async Task Word_two_file_batch_through_ConversionService_completes_both_files()
    {
        using var dir = new TempDir();
        var service = new ConversionService(ConverterCatalog.CreateRegistry(), () => EnginePreference.WordOnly);
        var requests = new[]
        {
            new ConversionRequest(Samples.Path("sample.pdf"), Formats.Docx, dir.Root),
            new ConversionRequest(Samples.Path("sample.docx"), Formats.Pdf, dir.Root),
        };

        // EndBatchAsync runs in the service's finally block; reaching the assertions means it did not throw.
        var results = await TestSetup.WithTimeout(
            service.ConvertManyAsync(requests, cancellationToken: CancellationToken.None),
            WordTimeout + WordTimeout, "Word two-file batch");

        Assert.Equal(2, results.Count);
        for (var i = 0; i < results.Count; i++)
        {
            Assert.True(results[i].Status == ConversionStatus.Completed,
                $"Item {i} ({results[i].Request.InputPath}) was {results[i].Status}: {results[i].ErrorCode} {results[i].ErrorMessage}");
        }
    }
}
