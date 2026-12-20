using System.Globalization;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Formatting values that a style (chain) contributes. Null = not specified.</summary>
internal sealed class StyleProps
{
    public bool? Bold;
    public bool? Italic;
    public bool? Underline;
    public double? SizePt;
    public bool? Hidden;
    public int? Heading;
    public string? Align;
    public double? Before;
    public double? After;
    public int? NumId;
    public int? Ilvl;

    /// <summary>Fills every still-empty field from <paramref name="other"/>.</summary>
    public void FillFrom(StyleProps other)
    {
        Bold ??= other.Bold;
        Italic ??= other.Italic;
        Underline ??= other.Underline;
        SizePt ??= other.SizePt;
        Hidden ??= other.Hidden;
        Heading ??= other.Heading;
        Align ??= other.Align;
        Before ??= other.Before;
        After ??= other.After;
        NumId ??= other.NumId;
        Ilvl ??= other.Ilvl;
    }
}

/// <summary>Resolves paragraph and character styles (including basedOn chains) of a document.</summary>
internal sealed class DocxStyles
{
    private static readonly Regex HeadingName =
        new(@"^(heading|başlık|baslik|balk)([1-6])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly Dictionary<string, Style> _styles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StyleProps> _paraCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StyleProps> _charCache = new(StringComparer.Ordinal);
    private readonly StyleProps _defaults = new();
    private string? _defaultParagraphStyleId;

    public DocxStyles(MainDocumentPart main)
    {
        Styles? styles = null;
        try { styles = main.StyleDefinitionsPart?.Styles; }
        catch (Exception) { /* damaged styles part: continue without styles */ }
        if (styles is null) return;

        foreach (var s in styles.Elements<Style>())
        {
            var id = s.StyleId?.Value;
            if (string.IsNullOrEmpty(id)) continue;
            _styles[id] = s;
            bool isDefault = s.Default?.Value == true;
            if (isDefault && s.Type?.InnerText == "paragraph") _defaultParagraphStyleId = id;
        }

        var dd = styles.DocDefaults;
        if (dd is not null)
        {
            ReadRunProps(dd.RunPropertiesDefault?.RunPropertiesBaseStyle, _defaults);
            ReadParagraphProps(dd.ParagraphPropertiesDefault?.ParagraphPropertiesBaseStyle, _defaults);
        }
    }

    /// <summary>Effective properties of a paragraph style (falls back to the default paragraph style and docDefaults).</summary>
    public StyleProps ResolveParagraph(string? styleId)
    {
        var key = styleId ?? _defaultParagraphStyleId ?? string.Empty;
        if (_paraCache.TryGetValue(key, out var cached)) return cached;
        var result = new StyleProps();
        if (key.Length > 0) result.FillFrom(ResolveChain(key));
        if (_defaultParagraphStyleId is not null && _defaultParagraphStyleId != key)
            result.FillFrom(ResolveChain(_defaultParagraphStyleId));
        result.FillFrom(_defaults);
        _paraCache[key] = result;
        return result;
    }

    /// <summary>numId set in the pPr of a (numbering) style or its basedOn chain; used by numStyleLink.</summary>
    public int? NumIdOfStyle(string? styleId) =>
        string.IsNullOrEmpty(styleId) || !_styles.ContainsKey(styleId) ? null : ResolveChain(styleId).NumId;

    /// <summary>Effective properties of a character style (no defaults).</summary>
    public StyleProps ResolveCharacter(string? styleId)
    {
        if (string.IsNullOrEmpty(styleId)) return new StyleProps();
        if (_charCache.TryGetValue(styleId, out var cached)) return cached;
        var r = ResolveChain(styleId);
        _charCache[styleId] = r;
        return r;
    }

    private StyleProps ResolveChain(string styleId)
    {
        var result = new StyleProps();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = styleId;
        for (var depth = 0; depth < 20 && current is not null && seen.Add(current); depth++)
        {
            if (!_styles.TryGetValue(current, out var style)) break;
            var own = new StyleProps();
            ReadRunProps(style.StyleRunProperties, own);
            ReadParagraphProps(style.StyleParagraphProperties, own);
            own.Heading = HeadingFromName(current) ?? HeadingFromName(style.StyleName?.Val?.Value) ?? own.Heading;
            result.FillFrom(own);
            current = style.BasedOn?.Val?.Value;
        }
        return result;
    }

    private static int? HeadingFromName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var m = HeadingName.Match(name.Replace(" ", string.Empty));
        return m.Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : null;
    }

    internal static bool? OnOff(OnOffType? e)
    {
        if (e is null) return null;
        bool? v = e.Val?.Value;
        return v ?? true;
    }

    internal static bool? UnderlineOf(Underline? u)
    {
        if (u is null) return null;
        var v = u.Val?.InnerText;
        return v is null || v.Length == 0 ? true : v != "none";
    }

    internal static double? HalfPoints(FontSize? fs)
    {
        var s = fs?.Val?.InnerText;
        return s is not null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var hp) && hp > 0
            ? hp / 2.0 : null;
    }

    internal static double? TwipsToPt(string? s) =>
        s is not null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t / 20.0 : null;

    /// <summary>Reads bold/italic/underline/size from any run-properties container.</summary>
    internal static void ReadRunProps(OpenXmlElement? rPr, StyleProps target)
    {
        if (rPr is null) return;
        target.Bold = OnOff(rPr.GetFirstChild<Bold>()) ?? target.Bold;
        target.Italic = OnOff(rPr.GetFirstChild<Italic>()) ?? target.Italic;
        target.Underline = UnderlineOf(rPr.GetFirstChild<Underline>()) ?? target.Underline;
        target.SizePt = HalfPoints(rPr.GetFirstChild<FontSize>()) ?? target.SizePt;
        target.Hidden = OnOff(rPr.GetFirstChild<Vanish>()) ?? target.Hidden;
    }

    /// <summary>Reads outline level, alignment, spacing and numbering from any paragraph-properties container.</summary>
    internal static void ReadParagraphProps(OpenXmlElement? pPr, StyleProps target)
    {
        if (pPr is null) return;
        int? outline = pPr.GetFirstChild<OutlineLevel>()?.Val?.Value;
        if (outline is >= 0 and <= 5) target.Heading = outline.Value + 1;
        target.Align = pPr.GetFirstChild<Justification>()?.Val?.InnerText ?? target.Align;
        var sp = pPr.GetFirstChild<SpacingBetweenLines>();
        if (sp is not null)
        {
            target.Before = TwipsToPt(sp.Before?.InnerText) ?? target.Before;
            target.After = TwipsToPt(sp.After?.InnerText) ?? target.After;
        }
        var num = pPr.GetFirstChild<NumberingProperties>();
        if (num is not null)
        {
            target.NumId = num.NumberingId?.Val?.Value ?? target.NumId;
            target.Ilvl = num.NumberingLevelReference?.Val?.Value ?? target.Ilvl;
        }
    }
}
