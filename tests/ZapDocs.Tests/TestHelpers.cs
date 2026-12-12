using DocumentFormat.OpenXml.Packaging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using ZapDocs.Core;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace ZapDocs.Tests;

/// <summary>Paths to the sample files copied next to the test assembly.</summary>
public static class Samples
{
    public static string Path(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "Samples", name);
}

/// <summary>A unique folder under the system temp folder, deleted on Dispose.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ZapDocsTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Combine(string name) => System.IO.Path.Combine(Root, name);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch
        {
            // Best effort cleanup; a locked file must not fail the test run.
        }
    }
}

/// <summary>Synchronous progress sink. Unlike Progress&lt;T&gt; it records values immediately.</summary>
public sealed class RecordingProgress : IProgress<double>
{
    public List<double> Values { get; } = new();

    public void Report(double value) => Values.Add(value);
}

/// <summary>Configurable IConverter that records every call.</summary>
public class FakeConverter : IConverter
{
    private readonly Func<string, string, Task> _behaviour;

    public FakeConverter(
        string id,
        EngineKind engine = EngineKind.BuiltIn,
        string target = Formats.Docx,
        string[]? inputs = null,
        int priority = 10,
        bool available = true,
        Func<string, string, Task>? behaviour = null)
    {
        Id = id;
        Engine = engine;
        TargetFormat = target;
        InputExtensions = inputs ?? new[] { ".pdf" };
        OutputExtension = "." + target;
        Priority = priority;
        EngineName = "Engine " + id;
        Availability = () => available;
        _behaviour = behaviour ?? DefaultBehaviour;
    }

    /// <summary>(input, output) pairs in call order.</summary>
    public List<(string Input, string Output)> Calls { get; } = new();

    /// <summary>Replace to make IsAvailable() return something else or throw.</summary>
    public Func<bool> Availability { get; set; }

    public string Id { get; }
    public string EngineName { get; }
    public EngineKind Engine { get; }
    public string TargetFormat { get; }
    public IReadOnlyList<string> InputExtensions { get; }
    public string OutputExtension { get; }
    public int Priority { get; }

    public bool IsAvailable() => Availability();

    public async Task ConvertAsync(string inputPath, string outputPath, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        Calls.Add((inputPath, outputPath));
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(0.5);
        await _behaviour(inputPath, outputPath);
    }

    private static Task DefaultBehaviour(string input, string output)
    {
        File.WriteAllText(output, "fake output");
        return Task.CompletedTask;
    }
}

/// <summary>FakeConverter that also counts batch begin/end calls.</summary>
public sealed class FakeBatchConverter : FakeConverter, IBatchAwareConverter
{
    public FakeBatchConverter(
        string id,
        EngineKind engine = EngineKind.BuiltIn,
        string target = Formats.Docx,
        string[]? inputs = null,
        int priority = 10,
        bool available = true,
        Func<string, string, Task>? behaviour = null)
        : base(id, engine, target, inputs, priority, available, behaviour)
    {
    }

    public int BeginCount { get; private set; }

    public int EndCount { get; private set; }

    public Task BeginBatchAsync(CancellationToken cancellationToken)
    {
        BeginCount++;
        return Task.CompletedTask;
    }

    public Task EndBatchAsync()
    {
        EndCount++;
        return Task.CompletedTask;
    }
}

public static class TestHelpers
{
    /// <summary>Writes a small text file (creating parent folders) and returns its path.</summary>
    public static string CreateFile(string path, string content = "test")
    {
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>All text of a DOCX; paragraphs (including table cells) separated by "\n".</summary>
    public static string ReadDocxText(string path)
    {
        using var document = WordprocessingDocument.Open(path, false);
        var body = document.MainDocumentPart?.Document?.Body;
        if (body is null)
            return string.Empty;

        return string.Join("\n", body.Descendants<W.Paragraph>()
            .Select(p => string.Concat(p.Descendants<W.Text>().Select(t => t.Text))));
    }

    /// <summary>Paragraph style ids used in the body of a DOCX (paragraphs without a style are skipped).</summary>
    public static IReadOnlyList<string> ReadDocxParagraphStyleIds(string path)
    {
        using var document = WordprocessingDocument.Open(path, false);
        var body = document.MainDocumentPart?.Document?.Body;
        if (body is null)
            return Array.Empty<string>();

        return body.Descendants<W.Paragraph>()
            .Select(p => p.ParagraphProperties?.ParagraphStyleId?.Val?.Value)
            .Where(id => !string.IsNullOrEmpty(id))
            .Select(id => id!)
            .ToList();
    }

    /// <summary>True when the DOCX body contains at least one drawing (image).</summary>
    public static bool DocxHasDrawing(string path)
    {
        using var document = WordprocessingDocument.Open(path, false);
        var body = document.MainDocumentPart?.Document?.Body;
        return body is not null && body.Descendants<W.Drawing>().Any();
    }

    /// <summary>Words of each PDF page, joined by spaces.</summary>
    public static IReadOnlyList<string> ReadPdfPages(string path)
    {
        lock (ZapDocs.Converters.PdfPigGate.Sync)
        {
            return ReadPdfPagesCore(path);
        }
    }

    private static IReadOnlyList<string> ReadPdfPagesCore(string path)
    {
        using var document = PdfDocument.Open(path);
        var pages = new List<string>();
        for (var number = 1; number <= document.NumberOfPages; number++)
        {
            var page = document.GetPage(number);
            pages.Add(string.Join(" ", page.GetWords().Select(w => w.Text)));
        }
        return pages;
    }

    /// <summary>Text of all PDF pages, one page per line.</summary>
    public static string ReadPdfText(string path) => string.Join("\n", ReadPdfPages(path));
}
