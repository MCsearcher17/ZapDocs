using ZapDocs.Converters.BuiltIn;
using ZapDocs.Converters.Word;
using ZapDocs.Core;

namespace ZapDocs.Converters;

/// <summary>The single place where every engine shipped in ZapDocs v1 is registered.</summary>
public static class ConverterCatalog
{
    public static IReadOnlyList<IConverter> CreateDefault() =>
    [
        // Microsoft Word (COM, late bound). Priority 100, used only when Word is installed.
        new WordPdfToDocxConverter(),
        new WordDocxToPdfConverter(),
        new WordDocToTxtConverter(),

        // Built-in pure .NET engines. Priority 10, always available.
        new PdfToDocxConverter(),
        new DocxToPdfConverter(),
        new DocxToTxtConverter(),
    ];

    public static ConverterRegistry CreateRegistry() => new(CreateDefault());
}
