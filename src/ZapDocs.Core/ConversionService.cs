namespace ZapDocs.Core;

public enum ConversionStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Canceled,
}

/// <summary>One file to convert. <see cref="OutputDirectory"/> null = next to the source file.</summary>
public sealed record ConversionRequest(string InputPath, string TargetFormat, string? OutputDirectory);

public sealed record ConversionResult(
    ConversionRequest Request,
    ConversionStatus Status,
    string? OutputPath,
    string? EngineName,
    ConversionErrorCode? ErrorCode,
    string? ErrorMessage);

/// <summary>
/// Runs conversions one after another. In <see cref="EnginePreference.Auto"/> mode a failing engine
/// (e.g. Word crashed) is retried with the next available engine.
/// </summary>
public sealed class ConversionService
{
    private readonly ConverterRegistry _registry;
    private readonly Func<EnginePreference> _preference;

    public ConversionService(ConverterRegistry registry, Func<EnginePreference> preference)
    {
        _registry = registry;
        _preference = preference;
    }

    public ConverterRegistry Registry => _registry;

    /// <summary>
    /// Converts all requests sequentially. Callbacks are invoked on the calling thread's captured context when
    /// called from a UI thread (the method awaits without ConfigureAwait(false) for that reason).
    /// After cancellation the remaining requests are returned as <see cref="ConversionStatus.Canceled"/>.
    /// </summary>
    public async Task<IReadOnlyList<ConversionResult>> ConvertManyAsync(
        IReadOnlyList<ConversionRequest> requests,
        Action<int>? onItemStarted = null,
        Action<int, double>? onItemProgress = null,
        Action<int, ConversionResult>? onItemCompleted = null,
        CancellationToken cancellationToken = default)
    {
        var results = new ConversionResult[requests.Count];
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var started = new List<IBatchAwareConverter>();
        var preference = _preference();

        try
        {
            for (var i = 0; i < requests.Count; i++)
            {
                var req = requests[i];
                if (cancellationToken.IsCancellationRequested)
                {
                    results[i] = new ConversionResult(req, ConversionStatus.Canceled, null, null, null, null);
                    onItemCompleted?.Invoke(i, results[i]);
                    continue;
                }

                onItemStarted?.Invoke(i);
                var index = i;
                var progress = new Progress<double>(p => onItemProgress?.Invoke(index, Math.Clamp(p, 0, 1)));
                results[i] = await ConvertOneAsync(req, preference, reserved, started, progress, cancellationToken);
                onItemCompleted?.Invoke(i, results[i]);
            }
        }
        finally
        {
            foreach (var c in started)
            {
                try { await c.EndBatchAsync(); }
                catch (Exception ex) { Log.Error($"EndBatchAsync failed for {c.Id}", ex); }
            }
        }

        return results;
    }

    /// <summary>Converts a single file (convenience wrapper used by tests).</summary>
    public async Task<ConversionResult> ConvertAsync(ConversionRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var results = await ConvertManyAsync([request],
            onItemProgress: progress is null ? null : (_, p) => progress.Report(p),
            cancellationToken: cancellationToken);
        return results[0];
    }

    private async Task<ConversionResult> ConvertOneAsync(
        ConversionRequest req,
        EnginePreference preference,
        HashSet<string> reserved,
        List<IBatchAwareConverter> started,
        IProgress<double> progress,
        CancellationToken ct)
    {
        if (!File.Exists(req.InputPath))
            return Fail(req, ConversionErrorCode.InputNotFound, $"Input file not found: {req.InputPath}");

        if (!_registry.GetTargetFormats(req.InputPath).Contains(req.TargetFormat))
            return Fail(req, ConversionErrorCode.UnsupportedConversion,
                $"{Formats.NormalizeExtension(req.InputPath)} → {req.TargetFormat} is not supported.");

        var candidates = _registry.Resolve(req.InputPath, req.TargetFormat, preference);
        if (candidates.Count == 0)
            return Fail(req, ConversionErrorCode.NoEngineAvailable,
                $"No engine available for {Formats.NormalizeExtension(req.InputPath)} → {req.TargetFormat} ({preference}).");

        if (!string.IsNullOrWhiteSpace(req.OutputDirectory))
        {
            try { Directory.CreateDirectory(req.OutputDirectory); }
            catch (Exception ex)
            {
                return Fail(req, ConversionErrorCode.OutputWriteFailed, ex.Message);
            }
        }

        var outputPath = OutputPathResolver.GetUniquePath(req.InputPath, req.OutputDirectory, candidates[0].OutputExtension, reserved);
        ConversionResult? lastFailure = null;

        foreach (var converter in candidates)
        {
            if (ct.IsCancellationRequested)
                return new ConversionResult(req, ConversionStatus.Canceled, null, null, null, null);

            try
            {
                if (converter is IBatchAwareConverter batch && !started.Contains(batch))
                {
                    await batch.BeginBatchAsync(ct);
                    started.Add(batch);
                }

                Log.Info($"Converting '{req.InputPath}' → '{outputPath}' with {converter.Id}");
                progress.Report(0);
                await converter.ConvertAsync(req.InputPath, outputPath, progress, ct);
                progress.Report(1);
                Log.Info($"Done '{outputPath}'");
                return new ConversionResult(req, ConversionStatus.Completed, outputPath, converter.EngineName, null, null);
            }
            catch (OperationCanceledException)
            {
                TryDelete(outputPath);
                return new ConversionResult(req, ConversionStatus.Canceled, null, converter.EngineName, null, null);
            }
            catch (ConversionException ex)
            {
                TryDelete(outputPath);
                Log.Error($"{converter.Id} failed ({ex.Code}) for '{req.InputPath}'", ex);
                lastFailure = Fail(req, ex.Code, ex.Message, converter.EngineName);
                // Problems with the file itself will not be fixed by another engine.
                if (ex.Code is ConversionErrorCode.EncryptedPdf or ConversionErrorCode.ScannedPdfNeedsOcr
                    or ConversionErrorCode.FileLocked or ConversionErrorCode.InputNotFound)
                    return lastFailure;
            }
            catch (Exception ex)
            {
                TryDelete(outputPath);
                Log.Error($"{converter.Id} crashed for '{req.InputPath}'", ex);
                lastFailure = Fail(req, ConversionErrorCode.EngineFailed, ex.Message, converter.EngineName);
            }

            if (preference != EnginePreference.Auto)
                break;
        }

        return lastFailure!;
    }

    private static ConversionResult Fail(ConversionRequest req, ConversionErrorCode code, string message, string? engine = null) =>
        new(req, ConversionStatus.Failed, null, engine, code, message);

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Warn($"Could not delete partial output '{path}': {ex.Message}"); }
    }
}
