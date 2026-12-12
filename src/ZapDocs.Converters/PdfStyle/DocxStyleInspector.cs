using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace ZapDocs.Converters.PdfStyle;

public static partial class DocxStyleInspector
{
    /// <summary>
    /// Reads the effective style of every visible character of the DOCX: direct run formatting → character style chain
    /// → paragraph style chain (basedOn) → table style → docDefaults, with theme fonts resolved from theme1.xml.
    /// Bold/italic use "last explicit value wins" (an approximation of Word's toggle semantics).
    /// Skips mc:Fallback copies, m:oMath and field instructions/results. Read-only; never throws for odd markup
    /// (unreadable parts are skipped). Throws only when the file cannot be opened as a ZIP package.
    /// </summary>
    /// <param name="docxPath">Path of the .docx file.</param>
    /// <returns>Characters in document order: body first, then headers, footers, footnotes, endnotes.</returns>
    public static IReadOnlyList<DocxStyledChar> Read(string docxPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(docxPath);
        var result = new List<DocxStyledChar>();

        using var fs = new FileStream(docxPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        var resolver = new DocxStyleResolver(
            Wx.TryLoad(zip, "word/styles.xml")?.Root,
            Wx.TryLoad(zip, "word/theme/theme1.xml")?.Root);

        var names = zip.Entries
            .Select(e => e.FullName)
            .Where(n => Wx.TextPartName.IsMatch(n))
            .OrderBy(n => n.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(n => n, StringComparer.Ordinal)
            .ToList();

        foreach (var name in names)
        {
            var root = Wx.TryLoad(zip, name)?.Root;
            if (root == null)
                continue;
            var label = Wx.PartLabel(name);

            foreach (var para in DocxText.Collect(root))
            {
                var inBox = Wx.InTextBox(para.P);
                foreach (var group in para.Chars.GroupBy(c => c.Run))
                {
                    var rs = resolver.Resolve(para.P, group.Key);
                    var asciiStyle = new PdfTextStyle(rs.AsciiFamily, rs.HalfPoints / 2.0, rs.Bold, rs.Italic);
                    var hAnsiStyle = asciiStyle with { Family = rs.HAnsiFamily };
                    foreach (var ch in group)
                    {
                        var style = ch.Text[0] < 0x80 ? asciiStyle : hAnsiStyle;
                        result.Add(new DocxStyledChar(ch.Text, style, rs.VertAlign, label, inBox));
                    }
                }
            }
        }
        return result;
    }
}

/// <summary>Effective run properties relevant for fidelity checks.</summary>
internal readonly record struct ResolvedRun(
    string AsciiFamily, string HAnsiFamily, int HalfPoints, bool Bold, bool Italic, int VertAlign);

/// <summary>Resolves effective run properties from styles.xml and the theme.</summary>
internal sealed class DocxStyleResolver
{
    private struct State
    {
        public string Ascii;
        public string HAnsi;
        public int Hp;
        public bool Bold;
        public bool Italic;
        public int Va;
    }

    private readonly Dictionary<string, XElement> _styles = new(StringComparer.Ordinal);
    private readonly XElement? _docDefaultsRPr;
    private readonly string? _defaultParagraphStyle;
    private readonly string? _major;
    private readonly string? _minor;
    private readonly Dictionary<string, State> _prefixCache = new(StringComparer.Ordinal);

    public DocxStyleResolver(XElement? styles, XElement? theme)
    {
        if (styles != null)
        {
            foreach (var s in styles.Elements(Wx.Style))
            {
                var id = (string?)s.Attribute(Wx.StyleId);
                if (id == null)
                    continue;
                _styles[id] = s;
                var isDefault = (string?)s.Attribute(Wx.StyleDefault);
                if (_defaultParagraphStyle == null
                    && (string?)s.Attribute(Wx.StyleType) == "paragraph"
                    && (isDefault == "1" || string.Equals(isDefault, "true", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(isDefault, "on", StringComparison.OrdinalIgnoreCase)))
                {
                    _defaultParagraphStyle = id;
                }
            }
            _docDefaultsRPr = styles.Element(Wx.DocDefaults)?.Element(Wx.RPrDefault)?.Element(Wx.RPr);
        }

        if (theme != null)
        {
            _major = (string?)theme.Descendants(Wx.A + "majorFont").Elements(Wx.A + "latin").FirstOrDefault()?.Attribute("typeface");
            _minor = (string?)theme.Descendants(Wx.A + "minorFont").Elements(Wx.A + "latin").FirstOrDefault()?.Attribute("typeface");
        }
    }

    /// <summary>Effective properties of a run inside a paragraph.</summary>
    public ResolvedRun Resolve(XElement paragraph, XElement run)
    {
        var pStyle = Wx.ValOf(paragraph.Element(Wx.PPr), Wx.PStyle) ?? _defaultParagraphStyle;
        var tblStyle = Wx.ValOf(paragraph.Ancestors(Wx.Tbl).FirstOrDefault()?.Element(Wx.TblPr), Wx.TblStyle);
        var rPr = run.Element(Wx.RPr);
        var rStyle = Wx.ValOf(rPr, Wx.RStyle);

        var key = (tblStyle ?? "") + "|" + (pStyle ?? "") + "|" + (rStyle ?? "");
        if (!_prefixCache.TryGetValue(key, out var state))
        {
            state = new State { Ascii = "Times New Roman", HAnsi = "Times New Roman", Hp = 20 };
            Apply(ref state, _docDefaultsRPr);
            foreach (var style in Chain(tblStyle))
                Apply(ref state, style.Element(Wx.RPr));
            foreach (var style in Chain(pStyle))
                Apply(ref state, style.Element(Wx.RPr));
            foreach (var style in Chain(rStyle))
                Apply(ref state, style.Element(Wx.RPr));
            _prefixCache[key] = state;
        }

        Apply(ref state, rPr);
        return new ResolvedRun(state.Ascii, state.HAnsi, state.Hp, state.Bold, state.Italic, state.Va);
    }

    /// <summary>The style and its basedOn ancestors, base first.</summary>
    private List<XElement> Chain(string? id)
    {
        var list = new List<XElement>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (id != null && _styles.TryGetValue(id, out var style) && seen.Add(id))
        {
            list.Add(style);
            id = Wx.ValOf(style, Wx.BasedOn);
        }
        list.Reverse();
        return list;
    }

    private string? ThemeFont(string themeAttribute)
    {
        if (themeAttribute.StartsWith("major", StringComparison.OrdinalIgnoreCase))
            return _major;
        if (themeAttribute.StartsWith("minor", StringComparison.OrdinalIgnoreCase))
            return _minor;
        return null;
    }

    private void Apply(ref State s, XElement? rPr)
    {
        if (rPr == null)
            return;

        var rf = rPr.Element(Wx.RFonts);
        if (rf != null)
        {
            var asciiTheme = (string?)rf.Attribute(Wx.Ns + "asciiTheme");
            var ascii = (string?)rf.Attribute(Wx.Ns + "ascii");
            var hAnsiTheme = (string?)rf.Attribute(Wx.Ns + "hAnsiTheme");
            var hAnsi = (string?)rf.Attribute(Wx.Ns + "hAnsi");

            if (asciiTheme != null)
                s.Ascii = ThemeFont(asciiTheme) ?? s.Ascii;
            else if (ascii != null)
                s.Ascii = ascii;

            if (hAnsiTheme != null)
                s.HAnsi = ThemeFont(hAnsiTheme) ?? s.HAnsi;
            else if (hAnsi != null)
                s.HAnsi = hAnsi;
        }

        var sz = (string?)rPr.Element(Wx.Ns + "sz")?.Attribute(Wx.Val);
        if (sz != null && int.TryParse(sz, NumberStyles.Integer, CultureInfo.InvariantCulture, out var hp) && hp > 0)
            s.Hp = hp;

        var b = Wx.OnOff(rPr.Element(Wx.Bold));
        if (b.HasValue)
            s.Bold = b.Value;
        var i = Wx.OnOff(rPr.Element(Wx.Italic));
        if (i.HasValue)
            s.Italic = i.Value;

        var va = Wx.ValOf(rPr, Wx.VertAlign);
        if (va != null)
        {
            s.Va = va switch
            {
                "superscript" => 1,
                "subscript" => -1,
                _ => 0,
            };
        }
    }
}
