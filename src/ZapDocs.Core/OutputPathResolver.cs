namespace ZapDocs.Core;

/// <summary>Builds unique output paths: "report.docx", "report (1).docx", "report (2).docx" …</summary>
public static class OutputPathResolver
{
    /// <param name="inputPath">Source file.</param>
    /// <param name="outputDirectory">Target folder, or null/empty for "same folder as the source".</param>
    /// <param name="outputExtension">Extension with dot, e.g. ".docx".</param>
    /// <param name="reserved">Paths already promised to other jobs in the same batch (case-insensitive).</param>
    public static string GetUniquePath(string inputPath, string? outputDirectory, string outputExtension, ISet<string>? reserved = null)
    {
        var dir = string.IsNullOrWhiteSpace(outputDirectory)
            ? Path.GetDirectoryName(Path.GetFullPath(inputPath))!
            : outputDirectory;
        var baseName = Path.GetFileNameWithoutExtension(inputPath);
        var ext = outputExtension.StartsWith('.') ? outputExtension : "." + outputExtension;

        var candidate = Path.Combine(dir, baseName + ext);
        var n = 1;
        while (IsTaken(candidate, reserved))
        {
            candidate = Path.Combine(dir, $"{baseName} ({n}){ext}");
            n++;
        }
        reserved?.Add(candidate);
        return candidate;
    }

    private static bool IsTaken(string path, ISet<string>? reserved) =>
        File.Exists(path) || Directory.Exists(path) || (reserved?.Contains(path) ?? false);
}
