using System.Globalization;
using System.Xml.Linq;

namespace ZapDocs.Converters.PdfStyle;

public static partial class DocxStyleRestorer
{
    /// <summary>
    /// Sets docDefaults and the default paragraph style (Normal) to the PDF body style, gives the heading styles that
    /// were used the family/size/weight of their paragraphs and replaces the old default family in other styles.
    /// Returns true when the style sheet changed.
    /// </summary>
    private static bool UpdateStyles(
        XElement stylesRoot, string bodyFamily, int bodyHp, Dictionary<string, Dictionary<DocxTarget, int>> stats)
    {
        var styles = stylesRoot.Elements(Wx.Style).ToList();
        var byId = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var s in styles)
        {
            var id = (string?)s.Attribute(Wx.StyleId);
            if (id != null)
                byId[id] = s;
        }

        var normal = styles.FirstOrDefault(s =>
            (string?)s.Attribute(Wx.StyleType) == "paragraph" && IsTrue((string?)s.Attribute(Wx.StyleDefault)));
        var defaultsRPr = stylesRoot.Element(Wx.DocDefaults)?.Element(Wx.RPrDefault)?.Element(Wx.RPr);
        var oldFamily = ExplicitAscii(normal?.Element(Wx.RPr)) ?? ExplicitAscii(defaultsRPr);
        var changed = false;

        if (defaultsRPr != null)
        {
            SetStyleFont(defaultsRPr, bodyFamily, bodyHp);
            changed = true;
        }
        if (normal != null)
        {
            SetStyleFont(EnsureStyleRPr(normal), bodyFamily, bodyHp);
            changed = true;
        }

        var done = new HashSet<XElement>();
        if (normal != null)
            done.Add(normal);

        foreach (var (id, counts) in stats)
        {
            if (counts.Count == 0 || !byId.TryGetValue(id, out var style) || done.Contains(style) || !IsHeadingStyle(style))
                continue;

            var dominant = counts
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key.Family, StringComparer.Ordinal)
                .ThenBy(kv => kv.Key.HalfPoints)
                .First().Key;

            ApplyToStyle(style, dominant, done);
            var linked = Wx.ValOf(style, Wx.Link);
            if (linked != null && byId.TryGetValue(linked, out var linkedStyle))
                ApplyToStyle(linkedStyle, dominant, done);
            changed = true;
        }

        if (oldFamily != null)
        {
            foreach (var style in styles)
            {
                if (done.Contains(style))
                    continue;
                var rPr = style.Element(Wx.RPr);
                if (rPr != null && string.Equals(ExplicitAscii(rPr), oldFamily, StringComparison.OrdinalIgnoreCase))
                {
                    SetStyleFont(rPr, bodyFamily, 0);
                    changed = true;
                }
            }
        }
        return changed;
    }

    private static void ApplyToStyle(XElement style, DocxTarget target, HashSet<XElement> done)
    {
        var rPr = EnsureStyleRPr(style);
        SetStyleFont(rPr, target.Family, target.HalfPoints);
        Wx.SetRPrChild(rPr, "b", target.Bold ? null : "0");
        Wx.SetRPrChild(rPr, "bCs", target.Bold ? null : "0");
        Wx.SetRPrChild(rPr, "i", target.Italic ? null : "0");
        Wx.SetRPrChild(rPr, "iCs", target.Italic ? null : "0");
        done.Add(style);
    }

    /// <summary>Sets the fonts (and the size when <paramref name="halfPoints"/> &gt; 0) of a style's rPr.</summary>
    private static void SetStyleFont(XElement rPr, string family, int halfPoints)
    {
        var rf = rPr.Element(Wx.RFonts);
        var oldAscii = (string?)rf?.Attribute(Wx.Ns + "ascii");
        rf = SetFonts(rPr, family);

        var eastAsia = (string?)rf.Attribute(Wx.Ns + "eastAsia");
        if (eastAsia != null && oldAscii != null && string.Equals(eastAsia, oldAscii, StringComparison.OrdinalIgnoreCase))
            rf.SetAttributeValue(Wx.Ns + "eastAsia", family);

        if (halfPoints > 0)
        {
            var hp = halfPoints.ToString(CultureInfo.InvariantCulture);
            Wx.SetRPrChild(rPr, "sz", hp);
            Wx.SetRPrChild(rPr, "szCs", hp);
        }
    }

    private static string? ExplicitAscii(XElement? rPr) => (string?)rPr?.Element(Wx.RFonts)?.Attribute(Wx.Ns + "ascii");

    private static bool IsTrue(string? value) =>
        value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "on", StringComparison.OrdinalIgnoreCase);

    /// <summary>"heading N", "Title" or any style with an outline level (localized style ids keep the English w:name).</summary>
    private static bool IsHeadingStyle(XElement style)
    {
        var name = Wx.ValOf(style, Wx.Name)?.Trim().ToLowerInvariant();
        if (name != null)
        {
            if (name == "title")
                return true;
            if (name.StartsWith("heading ", StringComparison.Ordinal) && name.Length > 8 && char.IsDigit(name[8]))
                return true;
        }
        return style.Element(Wx.PPr)?.Element(Wx.OutlineLvl) != null;
    }

    /// <summary>The style's rPr, created at its schema position (after pPr) when missing.</summary>
    private static XElement EnsureStyleRPr(XElement style)
    {
        var rPr = style.Element(Wx.RPr);
        if (rPr != null)
            return rPr;

        rPr = new XElement(Wx.RPr);
        var pPr = style.Element(Wx.PPr);
        if (pPr != null)
        {
            pPr.AddAfterSelf(rPr);
            return rPr;
        }

        var later = style.Elements().FirstOrDefault(e =>
            e.Name.Namespace == Wx.Ns && e.Name.LocalName is "tblPr" or "trPr" or "tcPr" or "tblStylePr");
        if (later != null)
            later.AddBeforeSelf(rPr);
        else
            style.Add(rPr);
        return rPr;
    }
}
