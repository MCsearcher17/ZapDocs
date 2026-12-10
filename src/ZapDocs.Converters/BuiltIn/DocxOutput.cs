using ZapDocs.Core;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Writes an output file through a temp file so that no partial file is ever left behind.</summary>
internal static class DocxOutput
{
    public static void WriteAtomic(string output, Action<string> write)
    {
        var tmp = output + ".tmp";
        try
        {
            write(tmp);
            File.Move(tmp, output, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(tmp);
            throw new ConversionException(ConversionErrorCode.OutputWriteFailed, ex.Message, ex);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Warn($"Could not delete temp file '{path}': {ex.Message}"); }
    }
}
