using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;
using ZapDocs.Core;

namespace ZapDocs.Converters.PdfStyle;

/// <summary>Values of a /FontDescriptor that matter for bold/italic detection.</summary>
internal readonly record struct PdfFontDescriptorInfo(double? Weight, int? Flags, double? StemV, double? ItalicAngle);

/// <summary>
/// Reads /FontWeight, /Flags, /StemV and /ItalicAngle of the fonts of a PDF. PdfPig 0.1.14 does not expose the
/// font descriptor on <c>Letter</c> (only <c>FontDetails</c>: name, bold, italic, weight), so the raw objects are read:
/// <c>page.Dictionary</c> → /Resources (inherited through /Parent) → /Font (and /XObject forms) → font dictionary →
/// /FontDescriptor (for Type0 fonts via /DescendantFonts[0]), resolving references with
/// <c>document.Structure.GetObject</c>. Never throws; fonts that cannot be read are simply absent.
/// </summary>
internal sealed class PdfFontDescriptorReader
{
    private static readonly Regex SubsetTag = new("^[A-Z]{6}\\+", RegexOptions.CultureInvariant);
    private const int MaxDepth = 4;

    private readonly PdfDocument _document;
    private readonly Dictionary<string, PdfFontDescriptorInfo> _byName = new(StringComparer.Ordinal);
    private readonly HashSet<IndirectReference> _visited = [];

    public PdfFontDescriptorReader(PdfDocument document) => _document = document;

    /// <summary>Descriptor values for a font name as <c>Letter.FontName</c> reports it (with or without subset tag).</summary>
    public bool TryGet(string fontName, out PdfFontDescriptorInfo info)
    {
        if (_byName.TryGetValue(fontName, out info))
            return true;
        return _byName.TryGetValue(SubsetTag.Replace(fontName, string.Empty), out info);
    }

    /// <summary>Registers the fonts used on a page (resources are inherited from the page tree).</summary>
    public void ScanPage(Page page)
    {
        try
        {
            IToken? resources = null;
            DictionaryToken? node = page.Dictionary;
            for (var i = 0; i < 16 && node is not null; i++)
            {
                if (node.Data.TryGetValue("Resources", out resources))
                    break;
                node = node.Data.TryGetValue("Parent", out var parent) ? Resolve(parent) as DictionaryToken : null;
            }

            if (resources is not null)
                ScanResources(resources, 0);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Could not read the font resources of page {page.Number}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void ScanResources(IToken resourcesToken, int depth)
    {
        if (resourcesToken is IndirectReferenceToken resRef && !_visited.Add(resRef.Data))
            return;
        if (Resolve(resourcesToken) is not DictionaryToken resources)
            return;

        if (resources.Data.TryGetValue("Font", out var fontsToken) && Resolve(fontsToken) is DictionaryToken fonts)
        {
            foreach (var entry in fonts.Data)
            {
                try
                {
                    if (entry.Value is IndirectReferenceToken fontRef && !_visited.Add(fontRef.Data))
                        continue;
                    ReadFont(entry.Value);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warn($"Skipped font resource '{entry.Key}': {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        if (depth >= MaxDepth || !resources.Data.TryGetValue("XObject", out var xobjectsToken)
            || Resolve(xobjectsToken) is not DictionaryToken xobjects)
            return;

        foreach (var entry in xobjects.Data)
        {
            try
            {
                if (entry.Value is IndirectReferenceToken xRef && !_visited.Add(xRef.Data))
                    continue;
                if (Resolve(entry.Value) is StreamToken stream
                    && stream.StreamDictionary.Data.TryGetValue("Resources", out var formResources))
                    ScanResources(formResources, depth + 1);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warn($"Skipped form XObject '{entry.Key}': {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private void ReadFont(IToken fontToken)
    {
        if (Resolve(fontToken) is not DictionaryToken font)
            return;

        var baseFont = ReadName(font, "BaseFont");
        var descriptor = font.Data.TryGetValue("FontDescriptor", out var d) ? Resolve(d) as DictionaryToken : null;

        if (descriptor is null && font.Data.TryGetValue("DescendantFonts", out var descendants)
            && Resolve(descendants) is ArrayToken array && array.Data.Count > 0
            && Resolve(array.Data[0]) is DictionaryToken descendant)
        {
            baseFont ??= ReadName(descendant, "BaseFont");
            descriptor = descendant.Data.TryGetValue("FontDescriptor", out var dd) ? Resolve(dd) as DictionaryToken : null;
        }

        if (descriptor is null)
            return;

        baseFont ??= ReadName(descriptor, "FontName");
        if (string.IsNullOrEmpty(baseFont))
            return;

        var weight = ReadNumber(descriptor, "FontWeight");
        var flags = ReadNumber(descriptor, "Flags");
        var info = new PdfFontDescriptorInfo(
            weight,
            flags is { } f ? (int)Math.Clamp(f, int.MinValue, int.MaxValue) : null,
            ReadNumber(descriptor, "StemV"),
            ReadNumber(descriptor, "ItalicAngle"));

        _byName.TryAdd(baseFont, info);
        _byName.TryAdd(SubsetTag.Replace(baseFont, string.Empty), info);
    }

    private string? ReadName(DictionaryToken dictionary, string key) =>
        dictionary.Data.TryGetValue(key, out var token) && Resolve(token) is NameToken name ? name.Data : null;

    private double? ReadNumber(DictionaryToken dictionary, string key) =>
        dictionary.Data.TryGetValue(key, out var token) && Resolve(token) is NumericToken number ? number.Double : null;

    private IToken? Resolve(IToken? token)
    {
        for (var i = 0; i < 8 && token is IndirectReferenceToken reference; i++)
            token = _document.Structure.GetObject(reference.Data)?.Data;
        return token is IndirectReferenceToken ? null : token;
    }
}
