using System.Runtime.Versioning;

namespace ZapDocs.Converters.Word;

/// <summary>Detects whether Microsoft Word can be automated on this machine (cached).</summary>
[SupportedOSPlatform("windows")]
public static class WordDetector
{
    private static readonly Lazy<Type?> LazyType = new(Resolve, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>True when the COM ProgID "Word.Application" resolves. The result is cached for the process lifetime.</summary>
    public static bool IsInstalled() => LazyType.Value is not null;

    internal static Type? WordType => LazyType.Value;

    private static Type? Resolve()
    {
        try
        {
            if (!OperatingSystem.IsWindows())
                return null;
            return Type.GetTypeFromProgID("Word.Application", throwOnError: false);
        }
        catch
        {
            return null;
        }
    }
}
