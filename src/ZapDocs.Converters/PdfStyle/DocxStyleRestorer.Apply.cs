using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace ZapDocs.Converters.PdfStyle;

public static partial class DocxStyleRestorer
{
    private sealed class RunSegment
    {
        public RunSegment(DocxTarget? target) => Target = target;

        public DocxTarget? Target { get; }

        public List<XElement> Nodes { get; } = [];
    }

    /// <summary>
    /// Applies a plan to the runs of a paragraph: splits runs where the target changes, writes the formatting and
    /// inserts the restored word gaps. Returns the number of runs whose properties were set.
    /// </summary>
    private static int ApplyPlan(DocPara para, ParaPlan plan)
    {
        var byT = new Dictionary<XElement, List<int>>();
        for (var k = 0; k < para.Chars.Count; k++)
        {
            var t = para.Chars[k].T;
            if (!byT.TryGetValue(t, out var list))
            {
                list = [];
                byT[t] = list;
            }
            list.Add(k);
        }

        var changed = 0;
        foreach (var run in para.Runs.ToList())
            changed += RebuildRun(run, para.Chars, plan, byT);
        return changed;
    }

    private static int RebuildRun(XElement run, List<DocChar> chars, ParaPlan plan, Dictionary<XElement, List<int>> byT)
    {
        var parent = run.Parent;
        if (parent == null)
            return 0;

        var kids = run.Elements().Where(e => e.Name != Wx.RPr).ToList();
        var needs = false;
        foreach (var t in kids)
        {
            if (t.Name == Wx.T && byT.TryGetValue(t, out var idx) && idx.Any(k => plan.Targets[k] != null || plan.SpaceAfter[k]))
            {
                needs = true;
                break;
            }
        }
        if (!needs)
            return 0;

        var rPr = run.Element(Wx.RPr);
        foreach (var kid in kids)
            kid.Remove();

        var segments = new List<RunSegment>();
        RunSegment? current = null;
        DocxTarget? lastTarget = null;
        var haveLast = false;

        void Push(DocxTarget? segmentTarget, XElement node)
        {
            if (current == null || current.Target != segmentTarget)
            {
                current = new RunSegment(segmentTarget);
                segments.Add(current);
            }
            current.Nodes.Add(node);
        }

        foreach (var kid in kids)
        {
            if (kid.Name != Wx.T)
            {
                Push(current?.Target, kid);
                continue;
            }

            byT.TryGetValue(kid, out var indices);
            var pieces = SplitText(kid.Value, indices, chars, plan, ref lastTarget, ref haveLast);
            if (pieces == null)
            {
                Push(null, kid);
                continue;
            }
            foreach (var (pieceTarget, pieceText) in pieces)
            {
                var nt = new XElement(Wx.T, pieceText);
                if (pieceText.Length > 0
                    && (char.IsWhiteSpace(pieceText[0]) || char.IsWhiteSpace(pieceText[^1]) || pieceText.Contains("  ", StringComparison.Ordinal)))
                    nt.SetAttributeValue(Wx.XmlSpace, "preserve");
                Push(pieceTarget, nt);
            }
        }

        if (segments.Count == 0)
            return 0;

        var changed = 0;
        var newRuns = new List<XElement>();
        foreach (var segment in segments)
        {
            var nr = new XElement(run.Name);
            foreach (var a in run.Attributes())
                nr.Add(new XAttribute(a.Name, a.Value));
            if (rPr != null)
                nr.Add(new XElement(rPr));
            if (segment.Target != null)
            {
                var rp = nr.Element(Wx.RPr);
                if (rp == null)
                {
                    rp = new XElement(Wx.RPr);
                    nr.AddFirst(rp);
                }
                ApplyTarget(rp, segment.Target);
                changed++;
            }
            foreach (var node in segment.Nodes)
                nr.Add(node);
            newRuns.Add(nr);
        }

        run.ReplaceWith(newRuns);
        return changed;
    }

    /// <summary>
    /// Splits the text of one w:t into pieces of equal target and appends the restored spaces. Whitespace takes the
    /// target of the character before it (or the one after it at the start of a run). Returns null when the text
    /// needs no change at all.
    /// </summary>
    private static List<(DocxTarget? Target, string Text)>? SplitText(
        string s, List<int>? indices, List<DocChar> chars, ParaPlan plan, ref DocxTarget? lastTarget, ref bool haveLast)
    {
        var units = new List<(DocxTarget? Target, string Text, bool Ws, bool Space)>();
        var ptr = 0;
        for (var i = 0; i < s.Length;)
        {
            var len = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
            var text = s.Substring(i, len);
            if (indices != null && ptr < indices.Count && chars[indices[ptr]].Index == i)
            {
                var k = indices[ptr++];
                units.Add((plan.Targets[k], text, false, plan.SpaceAfter[k]));
            }
            else
            {
                units.Add((null, text, true, false));
            }
            i += len;
        }

        // Whitespace: previous character's target; leading whitespace without a predecessor: the next character's target.
        var pendingStart = -1;
        for (var u = 0; u < units.Count; u++)
        {
            var unit = units[u];
            if (!unit.Ws)
            {
                if (pendingStart >= 0)
                {
                    for (var q = pendingStart; q < u; q++)
                        units[q] = (unit.Target, units[q].Text, true, false);
                    pendingStart = -1;
                }
                lastTarget = unit.Target;
                haveLast = true;
            }
            else if (haveLast)
            {
                units[u] = (lastTarget, unit.Text, true, false);
            }
            else if (pendingStart < 0)
            {
                pendingStart = u;
            }
        }

        if (!units.Any(u => u.Target != null || u.Space))
            return null;

        var pieces = new List<(DocxTarget? Target, string Text)>();
        var sb = new StringBuilder();
        DocxTarget? pieceTarget = null;
        var open = false;
        foreach (var unit in units)
        {
            if (open && unit.Target != pieceTarget)
            {
                pieces.Add((pieceTarget, sb.ToString()));
                sb.Clear();
                open = false;
            }
            pieceTarget = unit.Target;
            open = true;
            sb.Append(unit.Text);
            if (unit.Space)
                sb.Append(' ');
        }
        if (open)
            pieces.Add((pieceTarget, sb.ToString()));
        return pieces;
    }

    /// <summary>Writes family, size, bold, italic (always explicit, also "off") and sub/superscript into an rPr, keeping all other properties.</summary>
    private static void ApplyTarget(XElement rPr, DocxTarget target)
    {
        SetFonts(rPr, target.Family);
        Wx.SetRPrChild(rPr, "b", target.Bold ? null : "0");
        Wx.SetRPrChild(rPr, "bCs", target.Bold ? null : "0");
        Wx.SetRPrChild(rPr, "i", target.Italic ? null : "0");
        Wx.SetRPrChild(rPr, "iCs", target.Italic ? null : "0");
        var hp = target.HalfPoints.ToString(CultureInfo.InvariantCulture);
        Wx.SetRPrChild(rPr, "sz", hp);
        Wx.SetRPrChild(rPr, "szCs", hp);
        if (target.VertAlign != 0)
            Wx.SetRPrChild(rPr, "vertAlign", target.VertAlign > 0 ? "superscript" : "subscript");
        else
            rPr.Element(Wx.VertAlign)?.Remove();

        // Word stretched/condensed the text (w:w 96–115 %, w:spacing) so that its substitute font matched the PDF's
        // line widths. The real font is metric-compatible with the PDF font and needs no such correction; left in
        // place it visibly distorts the text (e.g. diagram labels 14 % wider).
        rPr.Element(Wx.Ns + "w")?.Remove();
        rPr.Element(Wx.Ns + "spacing")?.Remove();
    }

    /// <summary>Sets w:rFonts ascii/hAnsi/cs and removes the theme attributes that would override them.</summary>
    private static XElement SetFonts(XElement rPr, string family)
    {
        var rf = rPr.Element(Wx.RFonts) ?? Wx.SetRPrChild(rPr, "rFonts", null);
        rf.Attribute(Wx.Ns + "asciiTheme")?.Remove();
        rf.Attribute(Wx.Ns + "hAnsiTheme")?.Remove();
        rf.Attribute(Wx.Ns + "cstheme")?.Remove();
        rf.SetAttributeValue(Wx.Ns + "ascii", family);
        rf.SetAttributeValue(Wx.Ns + "hAnsi", family);
        rf.SetAttributeValue(Wx.Ns + "cs", family);
        return rf;
    }
}
