using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ZapDocs.Converters.PdfStyle;

/// <summary>
/// WordprocessingML names and small XLinq / package helpers shared by <see cref="DocxStyleRestorer"/> and
/// <see cref="DocxStyleInspector"/>. All work is done on the XML with System.Xml.Linq so unknown markup is preserved.
/// </summary>
internal static class Wx
{
    public static readonly XNamespace Ns = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    public static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    public static readonly XNamespace Om = "http://schemas.openxmlformats.org/officeDocument/2006/math";
    public static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    public static readonly XName P = Ns + "p";
    public static readonly XName R = Ns + "r";
    public static readonly XName T = Ns + "t";
    public static readonly XName RPr = Ns + "rPr";
    public static readonly XName PPr = Ns + "pPr";
    public static readonly XName RFonts = Ns + "rFonts";
    public static readonly XName PStyle = Ns + "pStyle";
    public static readonly XName RStyle = Ns + "rStyle";
    public static readonly XName VertAlign = Ns + "vertAlign";
    public static readonly XName Val = Ns + "val";
    public static readonly XName Tbl = Ns + "tbl";
    public static readonly XName TblPr = Ns + "tblPr";
    public static readonly XName TblStyle = Ns + "tblStyle";
    public static readonly XName TxbxContent = Ns + "txbxContent";
    public static readonly XName FldChar = Ns + "fldChar";
    public static readonly XName FldCharType = Ns + "fldCharType";
    public static readonly XName InstrText = Ns + "instrText";
    public static readonly XName FldSimple = Ns + "fldSimple";
    public static readonly XName LastRenderedPageBreak = Ns + "lastRenderedPageBreak";
    public static readonly XName Style = Ns + "style";
    public static readonly XName StyleId = Ns + "styleId";
    public static readonly XName StyleType = Ns + "type";
    public static readonly XName StyleDefault = Ns + "default";
    public static readonly XName BasedOn = Ns + "basedOn";
    public static readonly XName Link = Ns + "link";
    public static readonly XName Name = Ns + "name";
    public static readonly XName DocDefaults = Ns + "docDefaults";
    public static readonly XName RPrDefault = Ns + "rPrDefault";
    public static readonly XName OutlineLvl = Ns + "outlineLvl";
    public static readonly XName Bold = Ns + "b";
    public static readonly XName Italic = Ns + "i";

    public static readonly XName Fallback = Mc + "Fallback";
    public static readonly XName Choice = Mc + "Choice";
    public static readonly XName AlternateContent = Mc + "AlternateContent";
    public static readonly XName OMath = Om + "oMath";
    public static readonly XName OMathPara = Om + "oMathPara";
    public static readonly XName XmlSpace = XNamespace.Xml + "space";

    /// <summary>Names of the parts that hold visible text.</summary>
    public static readonly Regex TextPartName = new(
        @"^word/(document|header\d*|footer\d*|footnotes|endnotes)\.xml$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsHeaderOrFooter(string partName) =>
        partName.StartsWith("word/header", StringComparison.OrdinalIgnoreCase)
        || partName.StartsWith("word/footer", StringComparison.OrdinalIgnoreCase);

    /// <summary>"word/header1.xml" → "header1".</summary>
    public static string PartLabel(string partName) => Path.GetFileNameWithoutExtension(partName);

    /// <summary>True when the element sits inside mc:Fallback or an Office Math element (both are never edited directly).</summary>
    public static bool InSkipped(XElement element)
    {
        for (XElement? a = element; a != null; a = a.Parent)
        {
            var n = a.Name;
            if (n == Fallback || n == OMath || n == OMathPara)
                return true;
        }
        return false;
    }

    /// <summary>True when the element sits inside Office Math.</summary>
    public static bool InMath(XElement element)
    {
        for (XElement? a = element; a != null; a = a.Parent)
        {
            if (a.Name == OMath || a.Name == OMathPara)
                return true;
        }
        return false;
    }

    /// <summary>True when the element is inside a w:txbxContent.</summary>
    public static bool InTextBox(XElement element) => element.Ancestors(TxbxContent).Any();

    /// <summary>Reads a CT_OnOff element: null when absent, false for val 0/false/off, otherwise true.</summary>
    public static bool? OnOff(XElement? element)
    {
        if (element == null)
            return null;
        var v = (string?)element.Attribute(Val);
        if (v == null)
            return true;
        return !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase) || v.Equals("off", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The w:val attribute of a child element, or null.</summary>
    public static string? ValOf(XElement? parent, XName child) => (string?)parent?.Element(child)?.Attribute(Val);

    // ---- rPr child order (CT_RPr) -------------------------------------------------------------------------------

    private static readonly string[] RPrOrderNames =
    [
        "rStyle", "rFonts", "b", "bCs", "i", "iCs", "caps", "smallCaps", "strike", "dstrike", "outline", "shadow",
        "emboss", "imprint", "noProof", "snapToGrid", "vanish", "webHidden", "color", "spacing", "w", "kern",
        "position", "sz", "szCs", "highlight", "u", "effect", "bdr", "shd", "fitText", "vertAlign", "rtl", "cs",
        "em", "lang", "eastAsianLayout", "specVanish", "oMath",
    ];

    private static readonly Dictionary<string, int> RPrOrder = BuildOrder();

    private static Dictionary<string, int> BuildOrder()
    {
        var d = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < RPrOrderNames.Length; i++)
            d[RPrOrderNames[i]] = i;
        return d;
    }

    private static int OrderOf(XElement e)
    {
        if (e.Name.Namespace == Ns)
        {
            if (RPrOrder.TryGetValue(e.Name.LocalName, out var i))
                return i;
            if (e.Name.LocalName == "rPrChange")
                return 2000;
        }
        return 1000; // unknown / extension elements (w14:*) come after the schema children
    }

    /// <summary>
    /// Sets (creates or replaces the attributes of) the w:&lt;localName&gt; child of an rPr, keeping the CT_RPr order.
    /// <paramref name="val"/> null writes the element without w:val.
    /// </summary>
    public static XElement SetRPrChild(XElement rPr, string localName, string? val)
    {
        var name = Ns + localName;
        var existing = rPr.Element(name);
        if (existing != null)
        {
            existing.RemoveAttributes();
            if (val != null)
                existing.SetAttributeValue(Val, val);
            return existing;
        }

        var el = new XElement(name);
        if (val != null)
            el.SetAttributeValue(Val, val);
        var order = RPrOrder.TryGetValue(localName, out var o) ? o : 1000;
        foreach (var c in rPr.Elements())
        {
            if (OrderOf(c) > order)
            {
                c.AddBeforeSelf(el);
                return el;
            }
        }
        rPr.Add(el);
        return el;
    }

    // ---- XML / package IO -------------------------------------------------------------------------------------

    /// <summary>Parses a part; null when it is not well-formed XML.</summary>
    public static XDocument? TryLoad(Stream stream)
    {
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(stream, settings);
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>Loads a ZIP entry as XML; null when the entry is missing or malformed.</summary>
    public static XDocument? TryLoad(ZipArchive zip, string entryName)
    {
        var entry = zip.GetEntry(entryName);
        if (entry == null)
            return null;
        using var s = entry.Open();
        return TryLoad(s);
    }

    /// <summary>Serializes a document as UTF-8 without BOM, keeping its XML declaration.</summary>
    public static byte[] Serialize(XDocument doc)
    {
        using var ms = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = false,
            OmitXmlDeclaration = false,
            NewLineHandling = NewLineHandling.None,
        };
        using (var xw = XmlWriter.Create(ms, settings))
            doc.Save(xw);
        return ms.ToArray();
    }

    /// <summary>
    /// Rewrites the package: every entry is copied unchanged except those in <paramref name="replaced"/>.
    /// The new file is written next to the original and moved over it only when complete.
    /// </summary>
    public static void RewritePackage(string path, IReadOnlyDictionary<string, byte[]> replaced)
    {
        var tmp = path + ".zdrestore-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var zin = new ZipArchive(src, ZipArchiveMode.Read))
            using (var dst = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zout = new ZipArchive(dst, ZipArchiveMode.Create))
            {
                foreach (var e in zin.Entries)
                {
                    var ne = zout.CreateEntry(e.FullName, CompressionLevel.Optimal);
                    try { ne.LastWriteTime = e.LastWriteTime; }
                    catch (ArgumentOutOfRangeException) { /* keep the default timestamp */ }

                    if (e.FullName.EndsWith('/'))
                        continue;
                    using var ws = ne.Open();
                    if (replaced.TryGetValue(e.FullName, out var bytes))
                    {
                        ws.Write(bytes, 0, bytes.Length);
                    }
                    else
                    {
                        using var rs = e.Open();
                        rs.CopyTo(ws);
                    }
                }
            }
            File.Move(tmp, path, true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); }
            catch (Exception) { /* best effort */ }
            throw;
        }
    }
}
