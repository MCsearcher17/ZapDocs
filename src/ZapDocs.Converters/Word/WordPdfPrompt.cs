using System.Runtime.Versioning;
using Microsoft.Win32;
using ZapDocs.Core;

namespace ZapDocs.Converters.Word;

/// <summary>
/// When Word opens a PDF it shows "Word will now convert your PDF to an editable Word document…".
/// Word runs invisibly under ZapDocs, so nobody can click OK and the conversion would hang until the watchdog
/// kills Word. Word's own "Don't show this message again" checkbox stores
/// HKCU\Software\Microsoft\Office\&lt;version&gt;\Word\Options\DisableConvertPdfWarning = 1; this class sets the same
/// per-user option (only when it is not set yet) before ZapDocs opens a PDF in Word.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WordPdfPrompt
{
    private const string ValueName = "DisableConvertPdfWarning";
    private static readonly object Gate = new();
    private static bool _done;

    /// <param name="wordVersion">Application.Version, e.g. "16.0". Null → read from the registered Word ProgID.</param>
    public static void EnsureSuppressed(string? wordVersion)
    {
        lock (Gate)
        {
            if (_done)
                return;
            _done = true;
        }

        string[] versions = [string.IsNullOrWhiteSpace(wordVersion) ? RegisteredWordVersion() : wordVersion];
        foreach (var version in versions)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey($@"Software\Microsoft\Office\{version}\Word\Options", writable: true);
                if (key is null)
                    continue;
                if (key.GetValue(ValueName) is int existing && existing == 1)
                    continue;
                key.SetValue(ValueName, 1, RegistryValueKind.DWord);
                Log.Info($"Set Word {version} option {ValueName}=1 (skip the PDF conversion prompt).");
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not set Word option {ValueName} for {version}: {ex.Message}");
            }
        }
    }

    /// <summary>"Word.Application.16" (HKCR\Word.Application\CurVer) → "16.0"; "16.0" when unknown.</summary>
    private static string RegisteredWordVersion()
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey(@"Word.Application\CurVer");
            if (key?.GetValue(null) is string progId)
            {
                var last = progId[(progId.LastIndexOf('.') + 1)..];
                if (int.TryParse(last, out var major) && major > 0)
                    return major + ".0";
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read the Word version from the registry: {ex.Message}");
        }
        return "16.0";
    }
}
