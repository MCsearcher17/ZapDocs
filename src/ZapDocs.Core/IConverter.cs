namespace ZapDocs.Core;

/// <summary>Which family of engine a converter belongs to.</summary>
public enum EngineKind
{
    /// <summary>Microsoft Word, driven through COM automation. Only works when Word is installed.</summary>
    Word,

    /// <summary>Pure .NET code shipped inside ZapDocs (PdfPig, Open XML SDK). Always available.</summary>
    BuiltIn,
}

/// <summary>User setting that decides which engines may be used.</summary>
public enum EnginePreference
{
    /// <summary>Prefer Word when it is installed, fall back to the built-in engine.</summary>
    Auto,

    /// <summary>Only use Word. Conversions fail with <see cref="ConversionErrorCode.NoEngineAvailable"/> when Word is missing.</summary>
    WordOnly,

    /// <summary>Never start Word.</summary>
    BuiltInOnly,
}

/// <summary>
/// One conversion engine for one source format → one target format.
/// Implementations must be thread-safe for sequential calls and must honour cancellation.
/// </summary>
public interface IConverter
{
    /// <summary>Stable id, e.g. "pdf-docx-word" or "docx-txt-builtin".</summary>
    string Id { get; }

    /// <summary>Human readable engine name shown in the UI/log, e.g. "Microsoft Word" or "ZapDocs".</summary>
    string EngineName { get; }

    EngineKind Engine { get; }

    /// <summary>Target format key (lower-case, no dot): "docx", "pdf" or "txt". See <see cref="Formats"/>.</summary>
    string TargetFormat { get; }

    /// <summary>Accepted input extensions, lower-case with dot, e.g. [".pdf"].</summary>
    IReadOnlyList<string> InputExtensions { get; }

    /// <summary>Output extension, lower-case with dot, e.g. ".docx".</summary>
    string OutputExtension { get; }

    /// <summary>Higher value wins when several available converters match. Word = 100, built-in = 10.</summary>
    int Priority { get; }

    /// <summary>Cheap check whether this engine can run on this machine. May be cached by the implementation.</summary>
    bool IsAvailable();

    /// <summary>
    /// Converts <paramref name="inputPath"/> to <paramref name="outputPath"/>.
    /// The output path is final and unique; the converter must write exactly that file.
    /// Report progress in the range 0..1. Throw <see cref="ConversionException"/> for expected failures
    /// and <see cref="OperationCanceledException"/> on cancellation. Never leave a partial output file behind.
    /// </summary>
    Task ConvertAsync(string inputPath, string outputPath, IProgress<double>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// Optional: converters that hold an expensive resource (e.g. one Word instance) across a batch.
/// <see cref="ConversionService"/> calls <see cref="BeginBatchAsync"/> before the first file of a batch that uses the
/// converter and <see cref="EndBatchAsync"/> after the last one (also on failure / cancellation).
/// </summary>
public interface IBatchAwareConverter : IConverter
{
    Task BeginBatchAsync(CancellationToken cancellationToken);
    Task EndBatchAsync();
}
