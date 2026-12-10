namespace ZapDocs.Core;

/// <summary>Format keys and extension helpers shared by all layers.</summary>
public static class Formats
{
    public const string Pdf = "pdf";
    public const string Docx = "docx";
    public const string Txt = "txt";

    /// <summary>Extensions ZapDocs v1 accepts as input (lower-case, with dot).</summary>
    public static readonly IReadOnlyList<string> SupportedInputExtensions = [".pdf", ".docx", ".doc"];

    /// <summary>Normalises "PDF", ".pdf", "C:\a\b.PDF" → ".pdf".</summary>
    public static string NormalizeExtension(string pathOrExtension)
    {
        ArgumentNullException.ThrowIfNull(pathOrExtension);
        var ext = pathOrExtension.Contains('.') ? Path.GetExtension(pathOrExtension) : "." + pathOrExtension;
        return ext.ToLowerInvariant();
    }

    public static bool IsSupportedInput(string path) =>
        SupportedInputExtensions.Contains(NormalizeExtension(path));

    /// <summary>Upper-case label for the UI, e.g. "docx" → "DOCX".</summary>
    public static string Label(string formatKey) => formatKey.ToUpperInvariant();
}
