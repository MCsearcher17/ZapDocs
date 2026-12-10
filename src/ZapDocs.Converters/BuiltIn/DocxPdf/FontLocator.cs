namespace ZapDocs.Converters.BuiltIn.DocxPdf;

/// <summary>Regular/bold/italic/bold-italic faces of one font family.</summary>
internal sealed class FontFamilySet
{
    public FontFamilySet(TtfFont regular, TtfFont? bold, TtfFont? italic, TtfFont? boldItalic)
    {
        Regular = regular;
        Bold = bold;
        Italic = italic;
        BoldItalic = boldItalic;
    }

    public TtfFont Regular { get; }
    public TtfFont? Bold { get; }
    public TtfFont? Italic { get; }
    public TtfFont? BoldItalic { get; }

    /// <summary>The face for a style; missing variants fall back towards the regular face.</summary>
    public TtfFont Get(bool bold, bool italic)
    {
        if (bold && italic) return BoldItalic ?? Bold ?? Italic ?? Regular;
        if (bold) return Bold ?? Regular;
        if (italic) return Italic ?? Regular;
        return Regular;
    }
}

/// <summary>Finds usable TrueType fonts in the Windows fonts folder (cached for the process).</summary>
internal static class FontLocator
{
    private static readonly object Gate = new();
    private static FontFamilySet? _cached;
    private static bool _searched;

    private static readonly string[][] Families =
    [
        ["arial.ttf", "arialbd.ttf", "ariali.ttf", "arialbi.ttf"],
        ["segoeui.ttf", "segoeuib.ttf", "segoeuii.ttf", "segoeuiz.ttf"],
        ["calibri.ttf", "calibrib.ttf", "calibrii.ttf", "calibriz.ttf"],
    ];

    /// <summary>Returns the best font family or null when no usable .ttf exists.</summary>
    public static FontFamilySet? Find()
    {
        lock (Gate)
        {
            if (!_searched)
            {
                _cached = Search();
                _searched = _cached is not null;
            }
            return _cached;
        }
    }

    private static FontFamilySet? Search()
    {
        string dir;
        try { dir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts); }
        catch (Exception) { return null; }
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;

        foreach (var fam in Families)
        {
            var regular = Load(dir, fam[0]);
            if (regular is null) continue;
            return new FontFamilySet(regular, Load(dir, fam[1]), Load(dir, fam[2]), Load(dir, fam[3]));
        }

        try
        {
            var attempts = 0;
            TtfFont? firstUsable = null;
            foreach (var file in Directory.EnumerateFiles(dir, "*.ttf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (attempts++ >= 60) break;
                if (new FileInfo(file).Length > 12 * 1024 * 1024) continue;
                var font = TtfFont.TryLoad(file);
                if (font is null || font.GetGlyph('a') == 0) continue;
                firstUsable ??= font;
                if (font.GetGlyph(0x11F) != 0 && font.GetGlyph(0x131) != 0 && font.GetGlyph(0x15F) != 0)
                    return new FontFamilySet(font, null, null, null);
            }
            return firstUsable is null ? null : new FontFamilySet(firstUsable, null, null, null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static TtfFont? Load(string dir, string file)
    {
        var path = Path.Combine(dir, file);
        if (!File.Exists(path)) return null;
        var font = TtfFont.TryLoad(path);
        return font is not null && font.GetGlyph('a') != 0 ? font : null;
    }
}
