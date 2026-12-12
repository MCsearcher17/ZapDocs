using System.Xml.Linq;

namespace ZapDocs.Converters.PdfStyle;

/// <summary>One visible (non-whitespace) character inside a w:t element.</summary>
/// <param name="Run">The w:r that holds it.</param>
/// <param name="T">The w:t that holds it.</param>
/// <param name="Index">UTF-16 offset inside <paramref name="T"/>.Value.</param>
/// <param name="Length">1, or 2 for a surrogate pair.</param>
/// <param name="Text">The character as a string.</param>
/// <param name="VertAlign">0 baseline, 1 superscript, -1 subscript (direct run formatting).</param>
/// <param name="Pos">Position in the paragraph's text stream; two chars are adjacent when their positions differ by 1.</param>
internal readonly record struct DocChar(XElement Run, XElement T, int Index, int Length, string Text, int VertAlign, int Pos);

/// <summary>A paragraph with its editable runs and visible characters.</summary>
internal sealed class DocPara
{
    public DocPara(XElement p) => P = p;

    public XElement P { get; }

    public List<XElement> Runs { get; } = [];

    public List<DocChar> Chars { get; } = [];

    /// <summary>The paragraph's w:pStyle id, or null.</summary>
    public string? StyleId => Wx.ValOf(P.Element(Wx.PPr), Wx.PStyle);
}

/// <summary>Collects paragraphs, runs and characters from a WordprocessingML part. Never throws for odd markup.</summary>
internal static class DocxText
{
    /// <summary>
    /// All paragraphs of the part that hold editable text runs, in document order. Skips mc:Fallback copies,
    /// Office Math, field instructions/results and runs inside simple fields. <paramref name="allowFallback"/> lets a
    /// paragraph that itself lives inside mc:Fallback be collected (used to mirror changes into the VML copies).
    /// </summary>
    public static List<DocPara> Collect(XElement root, bool allowFallback = false)
    {
        var result = new List<DocPara>();
        var map = new Dictionary<XElement, DocPara>();
        var depth = 0;

        foreach (var r in root.Descendants(Wx.R).ToList())
        {
            if (allowFallback ? Wx.InMath(r) : Wx.InSkipped(r))
                continue;

            var field = false;
            foreach (var c in r.Elements())
            {
                if (c.Name == Wx.FldChar)
                {
                    field = true;
                    var type = (string?)c.Attribute(Wx.FldCharType);
                    if (type == "begin")
                        depth++;
                    else if (type == "end" && depth > 0)
                        depth--;
                }
                else if (c.Name == Wx.InstrText)
                {
                    field = true;
                }
            }

            if (field || depth > 0 || r.Parent?.Name == Wx.FldSimple)
                continue;

            var p = r.Ancestors(Wx.P).FirstOrDefault();
            if (p == null)
                continue;

            if (!map.TryGetValue(p, out var para))
            {
                para = new DocPara(p);
                map[p] = para;
                result.Add(para);
            }
            para.Runs.Add(r);
        }

        foreach (var para in result)
            FillChars(para);
        return result;
    }

    /// <summary>Builds <see cref="DocPara.Chars"/> from <see cref="DocPara.Runs"/>.</summary>
    public static void FillChars(DocPara para)
    {
        para.Chars.Clear();
        var pos = 0;
        foreach (var run in para.Runs)
        {
            var va = ReadVertAlign(run);
            foreach (var child in run.Elements())
            {
                if (child.Name == Wx.RPr || child.Name == Wx.LastRenderedPageBreak)
                    continue;
                if (child.Name != Wx.T)
                {
                    pos++; // tab, break, drawing, symbol … separate the text around them
                    continue;
                }

                var s = child.Value;
                for (var i = 0; i < s.Length;)
                {
                    var len = char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
                    if (!char.IsWhiteSpace(s, i))
                        para.Chars.Add(new DocChar(run, child, i, len, s.Substring(i, len), va, pos));
                    pos++;
                    i += len;
                }
            }
        }
    }

    /// <summary>Direct w:vertAlign of a run: 1 superscript, -1 subscript, 0 otherwise.</summary>
    public static int ReadVertAlign(XElement run)
    {
        var v = Wx.ValOf(run.Element(Wx.RPr), Wx.VertAlign);
        return v switch
        {
            "superscript" => 1,
            "subscript" => -1,
            _ => 0,
        };
    }
}
