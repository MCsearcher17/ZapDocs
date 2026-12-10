using ZapDocs.Core;

namespace ZapDocs.App.Services;

/// <summary>Supported files found by <see cref="FileScanner"/> plus the number of rejected files.</summary>
public sealed record ScanResult(IReadOnlyList<string> Files, int Unsupported);

/// <summary>Expands dropped / chosen paths into supported input files (folders are scanned recursively).</summary>
public static class FileScanner
{
    public static ScanResult Scan(IEnumerable<string> paths)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unsupported = 0;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            MaxRecursionDepth = 32,
        };

        foreach (var path in paths)
        {
            try
            {
                if (File.Exists(path))
                {
                    if (IsAcceptable(path))
                    {
                        if (seen.Add(path)) files.Add(path);
                    }
                    else
                    {
                        unsupported++;
                    }
                }
                else if (Directory.Exists(path))
                {
                    foreach (var file in Directory.EnumerateFiles(path, "*", options))
                    {
                        if (IsAcceptable(file) && seen.Add(file))
                            files.Add(file);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not scan '{path}': {ex.Message}");
            }
        }

        return new ScanResult(files, unsupported);
    }

    private static bool IsAcceptable(string path) =>
        Formats.IsSupportedInput(path) && !Path.GetFileName(path).StartsWith("~$", StringComparison.Ordinal);
}
