using System.Globalization;
using System.Xml.Linq;

namespace ZapDocs.Converters.PdfStyle;

/// <summary>Writes <see cref="MathNode"/> trees as Office Math (OMML) paragraphs that Word edits as real equations.</summary>
internal static class OmmlWriter
{
    private static readonly XNamespace M = Wx.Om;
    private static readonly XNamespace W = Wx.Ns;
    private const string MathFont = "Cambria Math";

    /// <summary>
    /// One paragraph for one equation row: centred; with a number, the equation sits on a centre tab and the number on
    /// a right tab at the text edge (the usual Word layout of numbered equations).
    /// </summary>
    /// <param name="row">The equation.</param>
    /// <param name="halfPoints">Font size (w:sz).</param>
    /// <param name="textWidthTwips">Width between the margins, for the tab stops.</param>
    /// <summary>An inline m:oMath for a formula inside a line of text.</summary>
    public static XElement Inline(MathRow row, int halfPoints) => new(M + "oMath", Children(row.Content, halfPoints));

    public static XElement Paragraph(MathRow row, int halfPoints, int textWidthTwips)
    {
        var math = new XElement(M + "oMath", Children(row.Content, halfPoints));
        var pPr = new XElement(W + "pPr");
        if (row.Number != null)
        {
            pPr.Add(new XElement(W + "tabs",
                Tab("center", textWidthTwips / 2),
                Tab("right", textWidthTwips)));
        }
        pPr.Add(new XElement(W + "spacing",
            new XAttribute(W + "before", "60"), new XAttribute(W + "after", "60"),
            new XAttribute(W + "line", "240"), new XAttribute(W + "lineRule", "auto")));
        pPr.Add(new XElement(W + "ind",
            new XAttribute(W + "left", "0"), new XAttribute(W + "right", "0"), new XAttribute(W + "firstLine", "0")));

        if (row.Number == null)
        {
            pPr.Add(new XElement(W + "jc", new XAttribute(W + "val", "center")));
            return new XElement(W + "p", pPr,
                new XElement(M + "oMathPara",
                    new XElement(M + "oMathParaPr", new XElement(M + "jc", new XAttribute(M + "val", "center"))),
                    math));
        }

        var size = halfPoints.ToString(CultureInfo.InvariantCulture);
        return new XElement(W + "p", pPr,
            new XElement(W + "r", new XElement(W + "tab")),
            math,
            new XElement(W + "r",
                new XElement(W + "rPr",
                    new XElement(W + "sz", new XAttribute(W + "val", size)),
                    new XElement(W + "szCs", new XAttribute(W + "val", size))),
                new XElement(W + "tab"),
                new XElement(W + "t", row.Number)));
    }

    private static XElement Tab(string kind, int pos) =>
        new(W + "tab", new XAttribute(W + "val", kind), new XAttribute(W + "pos", pos.ToString(CultureInfo.InvariantCulture)));

    /// <summary>The OMML children of a sequence: runs of equal style merged, structures as m:f, m:sSub …</summary>
    private static List<XElement> Children(MathSeq seq, int hp)
    {
        var result = new List<XElement>();
        string? style = null;
        var text = new System.Text.StringBuilder();

        void Flush()
        {
            if (text.Length > 0)
                result.Add(Run(text.ToString(), style ?? "p", hp));
            text.Clear();
            style = null;
        }

        foreach (var node in seq.Items)
        {
            switch (node)
            {
                case MathGlyph g:
                {
                    var s = StyleOf(g);
                    if (style != null && s != style)
                        Flush();
                    style = s;
                    text.Append(g.Text);
                    break;
                }
                case MathSpace sp:
                    if (style != null && style != "p")
                        Flush();
                    style = "p";
                    text.Append(sp.Text);
                    break;
                default:
                    Flush();
                    result.Add(Structure(node, hp));
                    break;
            }
        }
        Flush();
        return result;
    }

    private static int Scaled(int hp, double scale) =>
        scale >= 1 ? hp : Math.Max(2, (int)Math.Round(hp * scale, MidpointRounding.AwayFromZero));

    // Only letters carry the italic/upright distinction; digits and punctuation are upright in Word's math
    // (a math-italic period from the PDF would only split the run).
    private static string StyleOf(MathGlyph g) => (g.Bold, g.Italic && g.Text.Any(char.IsLetter)) switch
    {
        (true, true) => "bi",
        (true, false) => "b",
        (false, true) => "i",
        _ => "p",
    };

    private static XElement Structure(MathNode node, int hp) => node switch
    {
        MathFraction f => new XElement(M + "f",
            new XElement(M + "fPr", Ctrl(hp)),
            new XElement(M + "num", Children(f.Numerator, Scaled(hp, f.Scale))),
            new XElement(M + "den", Children(f.Denominator, Scaled(hp, f.Scale)))),
        MathScript { Sub: not null, Sup: not null } s => new XElement(M + "sSubSup",
            new XElement(M + "sSubSupPr", Ctrl(hp)),
            new XElement(M + "e", Children(s.Base, hp)),
            new XElement(M + "sub", Children(s.Sub, hp)),
            new XElement(M + "sup", Children(s.Sup, hp))),
        MathScript { Sub: not null } s => new XElement(M + "sSub",
            new XElement(M + "sSubPr", Ctrl(hp)),
            new XElement(M + "e", Children(s.Base, hp)),
            new XElement(M + "sub", Children(s.Sub!, hp))),
        MathScript s => new XElement(M + "sSup",
            new XElement(M + "sSupPr", Ctrl(hp)),
            new XElement(M + "e", Children(s.Base, hp)),
            new XElement(M + "sup", Children(s.Sup ?? new MathSeq(), hp))),
        MathRadical r => new XElement(M + "rad",
            new XElement(M + "radPr", new XElement(M + "degHide", new XAttribute(M + "val", "1")), Ctrl(hp)),
            new XElement(M + "deg"),
            new XElement(M + "e", Children(r.Body, hp))),
        MathDelimiter d => new XElement(M + "d",
            new XElement(M + "dPr",
                new XElement(M + "begChr", new XAttribute(M + "val", d.Open)),
                new XElement(M + "endChr", new XAttribute(M + "val", d.Close)),
                Ctrl(hp)),
            new XElement(M + "e", Children(d.Body, hp))),
        MathSeq s => new XElement(M + "box", new XElement(M + "e", Children(s, hp))),
        _ => Run(string.Empty, "p", hp),
    };

    /// <summary>m:ctrlPr carries the font of the structure's operators (bars, brackets).</summary>
    private static XElement Ctrl(int hp) => new(M + "ctrlPr", RunProperties(hp));

    private static XElement Run(string text, string style, int hp)
    {
        var run = new XElement(M + "r");
        if (style != "i")
            run.Add(new XElement(M + "rPr", new XElement(M + "sty", new XAttribute(M + "val", style))));
        run.Add(RunProperties(hp));
        var t = new XElement(M + "t", text);
        if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1])))
            t.SetAttributeValue(Wx.XmlSpace, "preserve");
        run.Add(t);
        return run;
    }

    private static XElement RunProperties(int hp)
    {
        var size = hp.ToString(CultureInfo.InvariantCulture);
        return new XElement(W + "rPr",
            new XElement(W + "rFonts", new XAttribute(W + "ascii", MathFont), new XAttribute(W + "hAnsi", MathFont)),
            new XElement(W + "sz", new XAttribute(W + "val", size)),
            new XElement(W + "szCs", new XAttribute(W + "val", size)));
    }
}
