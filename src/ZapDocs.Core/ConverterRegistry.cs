namespace ZapDocs.Core;

/// <summary>Finds the right converter for an input file and a target format.</summary>
public sealed class ConverterRegistry
{
    private readonly IReadOnlyList<IConverter> _converters;

    public ConverterRegistry(IEnumerable<IConverter> converters)
    {
        _converters = converters.ToList();
    }

    public IReadOnlyList<IConverter> All => _converters;

    /// <summary>
    /// Target formats offered for an input file, in a stable UI order (docx, pdf, txt), regardless of engine
    /// availability (a format whose only engine is missing still shows, the conversion then fails with a clear error).
    /// </summary>
    public IReadOnlyList<string> GetTargetFormats(string inputPath)
    {
        var ext = Formats.NormalizeExtension(inputPath);
        string[] order = [Formats.Docx, Formats.Pdf, Formats.Txt];
        return _converters
            .Where(c => c.InputExtensions.Contains(ext))
            .Select(c => c.TargetFormat)
            .Distinct()
            .OrderBy(f => OrderOf(order, f))
            .ToList();
    }

    /// <summary>Default target for a freshly dropped file: pdf → docx, docx/doc → pdf.</summary>
    public string? GetDefaultTargetFormat(string inputPath)
    {
        var ext = Formats.NormalizeExtension(inputPath);
        var targets = GetTargetFormats(inputPath);
        var preferred = ext == ".pdf" ? Formats.Docx : Formats.Pdf;
        return targets.Contains(preferred) ? preferred : targets.FirstOrDefault();
    }

    /// <summary>
    /// Available converters for the input/target pair that the preference allows, best first
    /// (higher <see cref="IConverter.Priority"/> first). Empty when nothing can run.
    /// </summary>
    public IReadOnlyList<IConverter> Resolve(string inputPath, string targetFormat, EnginePreference preference)
    {
        var ext = Formats.NormalizeExtension(inputPath);
        return _converters
            .Where(c => c.InputExtensions.Contains(ext) && c.TargetFormat == targetFormat)
            .Where(c => preference switch
            {
                EnginePreference.WordOnly => c.Engine == EngineKind.Word,
                EnginePreference.BuiltInOnly => c.Engine == EngineKind.BuiltIn,
                _ => true,
            })
            .Where(SafeIsAvailable)
            .OrderByDescending(c => c.Priority)
            .ToList();
    }

    private static int OrderOf(string[] order, string format)
    {
        var i = Array.IndexOf(order, format);
        return i < 0 ? int.MaxValue : i;
    }

    private static bool SafeIsAvailable(IConverter c)
    {
        try { return c.IsAvailable(); }
        catch (Exception ex)
        {
            Log.Warn($"IsAvailable() threw for {c.Id}: {ex.Message}");
            return false;
        }
    }
}
