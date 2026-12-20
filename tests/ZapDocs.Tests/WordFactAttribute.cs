using ZapDocs.Converters.Word;

namespace ZapDocs.Tests;

/// <summary>
/// A fact that needs Microsoft Word (COM automation). It is reported as <b>skipped</b>, not passed, when Word is
/// not installed or when the environment variable <c>ZAPDOCS_SKIP_WORD=1</c> is set (CI runners have no Office).
/// </summary>
public sealed class WordFactAttribute : FactAttribute
{
    public const string SkipVariable = "ZAPDOCS_SKIP_WORD";

    public WordFactAttribute()
    {
        var reason = SkipReason();
        if (reason is not null)
            Skip = reason;
    }

    /// <summary>Null when Word tests can run here, otherwise why they are skipped.</summary>
    public static string? SkipReason()
    {
        if (Environment.GetEnvironmentVariable(SkipVariable) is "1" or "true")
            return $"{SkipVariable} is set; Word engine tests are skipped (CI has no Microsoft Word).";
        if (!WordDetector.IsInstalled())
            return "Microsoft Word is not installed; Word engine tests are skipped.";
        return null;
    }
}
