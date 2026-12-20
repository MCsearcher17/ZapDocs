using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using ZapDocs.Converters.PdfStyle;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace ZapDocs.Tests;

/// <summary>
/// Figures that Word's PDF reflow takes apart: a rotated axis label written as one turned text box per piece, an axis
/// label whose first letter became a paragraph of its own, a plot with text beside it that Word wraps around a floating
/// picture, and empty table cells that make every row taller.
/// </summary>
public class RestorerFigureTests
{
    private static readonly XNamespace Wn = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";

    private const string Namespaces =
        "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
        "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
        "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
        "xmlns:wpg=\"http://schemas.microsoft.com/office/word/2010/wordprocessingGroup\" " +
        "xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\" " +
        "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" " +
        "xmlns:v=\"urn:schemas-microsoft-com:vml\" " +
        "xmlns:w14=\"http://schemas.microsoft.com/office/word/2010/wordml\" mc:Ignorable=\"w14\"";

    private static readonly PdfTextStyle Body = new("Times New Roman", 10, false, false);
    private static readonly PdfTextStyle Label = new("Times New Roman", 9, false, true);
    private static readonly PdfTextStyle LabelSub = new("Times New Roman", 7, false, true);

    /// <summary>Glyphs of one PDF text line, left to right.</summary>
    private static void Line(List<PdfStyledGlyph> glyphs, string text, double x, double y, PdfTextStyle? style = null,
        int page = 1, int script = 0)
    {
        var s = style ?? Body;
        var first = true;
        var gap = false;
        foreach (var c in text)
        {
            if (c == ' ')
            {
                x += 2.5;
                gap = true;
                continue;
            }

            glyphs.Add(new PdfStyledGlyph(c.ToString(), s, page, x, y, 0.5 * s.SizePt, gap, first, script));
            x += 0.5 * s.SizePt;
            first = false;
            gap = false;
        }
    }

    private static string Run(string text, int halfPoints = 20) =>
        $"<w:r><w:rPr><w:sz w:val=\"{halfPoints}\"/></w:rPr><w:t xml:space=\"preserve\">{text}</w:t></w:r>";

    private static string Para(string text, string pPr = "") => $"<w:p>{(pPr.Length > 0 ? $"<w:pPr>{pPr}</w:pPr>" : "")}{Run(text)}</w:p>";

    private static string TextBox(int id, string text, long x, long y, long cx, long cy, int halfPoints, string rot = "") =>
        $"<wps:wsp><wps:cNvPr id=\"{id}\" name=\"Rectangle {id}\"/><wps:cNvSpPr/><wps:spPr><a:xfrm{(rot.Length > 0 ? $" rot=\"{rot}\"" : "")}>" +
        $"<a:off x=\"{x}\" y=\"{y}\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></wps:spPr>" +
        $"<wps:txbx><w:txbxContent><w:p><w:pPr><w:spacing w:after=\"160\" w:line=\"259\" w:lineRule=\"auto\"/></w:pPr>{Run(text, halfPoints)}</w:p></w:txbxContent></wps:txbx>" +
        "<wps:bodyPr vert=\"horz\" lIns=\"0\" tIns=\"0\" rIns=\"0\" bIns=\"0\"><a:noAutofit/></wps:bodyPr></wps:wsp>";

    private static string Group(int id, long cx, long cy, string shapes) =>
        $"<a:graphic><a:graphicData uri=\"http://schemas.microsoft.com/office/word/2010/wordprocessingGroup\"><wpg:wgp><wpg:cNvGrpSpPr/>" +
        $"<wpg:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"{cx}\" cy=\"{cy}\"/></a:xfrm></wpg:grpSpPr>" +
        $"{shapes}</wpg:wgp></a:graphicData></a:graphic>";

    private static string InlineGroup(int id, long cx, long cy, string shapes) =>
        $"<w:r><mc:AlternateContent><mc:Choice Requires=\"wpg\"><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\">" +
        $"<wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:docPr id=\"{id}\" name=\"Group {id}\"/><wp:cNvGraphicFramePr/>{Group(id, cx, cy, shapes)}" +
        "</wp:inline></w:drawing></mc:Choice><mc:Fallback><w:pict><v:group style=\"width:100pt;height:100pt\"/></w:pict></mc:Fallback></mc:AlternateContent></w:r>";

    private static string AnchoredGroup(int id, long cx, long cy, string shapes) =>
        $"<w:r><mc:AlternateContent><mc:Choice Requires=\"wpg\"><w:drawing><wp:anchor distT=\"0\" distB=\"0\" distL=\"114300\" distR=\"114300\" " +
        "simplePos=\"0\" relativeHeight=\"1\" behindDoc=\"0\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\"><wp:simplePos x=\"0\" y=\"0\"/>" +
        "<wp:positionH relativeFrom=\"column\"><wp:posOffset>48500</wp:posOffset></wp:positionH>" +
        "<wp:positionV relativeFrom=\"paragraph\"><wp:posOffset>2513</wp:posOffset></wp:positionV>" +
        $"<wp:extent cx=\"{cx}\" cy=\"{cy}\"/><wp:effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/><wp:wrapSquare wrapText=\"bothSides\"/>" +
        $"<wp:docPr id=\"{id}\" name=\"Group {id}\"/><wp:cNvGraphicFramePr/>{Group(id, cx, cy, shapes)}" +
        "</wp:anchor></w:drawing></mc:Choice><mc:Fallback><w:pict><v:group style=\"position:absolute;width:100pt;height:100pt\"/></w:pict></mc:Fallback></mc:AlternateContent></w:r>";

    private static string WriteDocx(TempDir dir, string name, string bodyXml)
    {
        var path = dir.Combine(name);
        using (var doc = WordprocessingDocument.Create(path, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new W.Document(
                $"<w:document {Namespaces}><w:body>{bodyXml}" +
                "<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" w:left=\"1134\" w:header=\"708\" w:footer=\"708\" w:gutter=\"0\"/></w:sectPr>" +
                "</w:body></w:document>");
            main.Document.Save();
        }

        return path;
    }

    private static XElement LoadBody(string path)
    {
        using var doc = WordprocessingDocument.Open(path, false);
        using var s = doc.MainDocumentPart!.GetStream();
        return XDocument.Load(s).Root!.Element(Wn + "body")!;
    }

    private static void AssertValid(string path)
    {
        using var doc = WordprocessingDocument.Open(path, false);
        var errors = new OpenXmlValidator().Validate(doc).Select(e => $"{e.Path?.XPath}: {e.Description}").ToList();
        Assert.Empty(errors);
    }

    private static string TextOf(XElement e) => string.Concat(e.Descendants(Wn + "t").Select(t => t.Value));

    [Fact]
    public void Rotated_axis_label_pieces_become_one_vertical_text_box()
    {
        // "v_OUT (V)" turned by 90°: Word wrote five text boxes, each turned about its own centre.
        var shapes =
            TextBox(1, "v", 2958629, 842232, 67244, 130552, 18, "-5399999") +
            TextBox(2, "OUT", 2894692, 719475, 240655, 101539, 14, "-5399999") +
            TextBox(3, "(", 2948610, 550845, 210215, 135398, 18, "-5399999") +
            TextBox(4, ")", 2828474, 430709, 210215, 135398, 18, "-5399999") +
            TextBox(5, "V", 2888541, 490777, 210215, 135398, 18, "-5399999") +
            TextBox(6, "Cutoff", 3210611, 89916, 348135, 120354, 16);
        var bodyXml =
            Para("The output stays high until the input exceeds the threshold voltage of the transistor.") +
            $"<w:p>{InlineGroup(10, 5582730, 1624249, shapes)}</w:p>" +
            Para("Figure 2 - Inverter transfer characteristic.");

        var glyphs = new List<PdfStyledGlyph>();
        Line(glyphs, "The output stays high until the input exceeds the threshold voltage of the transistor.", 72, 700);
        Line(glyphs, "Cutoff", 300, 650, Label);
        Line(glyphs, "v", 250, 600, Label);
        Line(glyphs, "OUT", 254, 598, LabelSub, script: -1);
        Line(glyphs, "(V)", 270, 600, Label);
        Line(glyphs, "Figure 2 - Inverter transfer characteristic.", 200, 520);

        using var dir = new TempDir();
        var path = WriteDocx(dir, "rotated.docx", bodyXml);
        DocxStyleRestorer.Restore(path, new PdfStyleMap(glyphs, 1), CancellationToken.None);

        var body = LoadBody(path);
        var labels = body.Descendants(Wps + "wsp").Where(s => TextOf(s).Contains("OUT", StringComparison.Ordinal)).ToList();
        var label = Assert.Single(labels);
        Assert.Equal("vOUT (V)", TextOf(label));
        Assert.Equal("vert270", (string?)label.Element(Wps + "bodyPr")!.Attribute("vert"));
        Assert.Null(label.Descendants().First(e => e.Name.LocalName == "xfrm").Attribute("rot"));
        Assert.Equal(2, body.Descendants(Wps + "wsp").Count()); // the label and "Cutoff"
        Assert.DoesNotContain(body.Descendants(), e => e.Name.LocalName == "Fallback");
        AssertValid(path);
    }

    [Fact]
    public void Axis_label_letter_split_into_its_own_paragraph_goes_back_to_its_line()
    {
        // Under a plot: "Figure 5 - MOSFET inverter." on the left, "v_IN (V)" on the right of the same line. Word put
        // the lone "v" in a paragraph of its own and appended "IN (V)" to the caption.
        var bodyXml =
            Para("The circuit of the experiment is shown below together with its transfer curve.") +
            Para("v", "<w:jc w:val=\"center\"/>") +
            $"<w:p>{Run("Figure 5 - MOSFET inverter.")}<w:r><w:tab/></w:r>{Run("IN", 14)}{Run(" (V)", 18)}</w:p>";

        var glyphs = new List<PdfStyledGlyph>();
        Line(glyphs, "The circuit of the experiment is shown below together with its transfer curve.", 72, 700);
        Line(glyphs, "Figure 5 - MOSFET inverter.", 72, 600);
        Line(glyphs, "v", 400, 600, Label);
        Line(glyphs, "IN", 404.5, 598.5, LabelSub, script: -1);
        Line(glyphs, "(V)", 416, 600, Label);

        using var dir = new TempDir();
        var path = WriteDocx(dir, "split-label.docx", bodyXml);
        DocxStyleRestorer.Restore(path, new PdfStyleMap(glyphs, 1), CancellationToken.None);

        var paragraphs = LoadBody(path).Elements(Wn + "p").ToList();
        Assert.Equal(2, paragraphs.Count);
        Assert.Equal("Figure 5 - MOSFET inverter.vIN (V)", TextOf(paragraphs[1]));
        AssertValid(path);
    }

    [Fact]
    public void Text_beside_a_floating_plot_becomes_a_two_column_table()
    {
        // A plot on the left (axis numbers inside the drawing), explanation on the right, caption under the plot.
        var shapes = string.Concat(Enumerable.Range(0, 5).Select(i => TextBox(20 + i, i.ToString(), 100000 + i * 400000, 1500000, 67311, 120353, 16)));
        var bodyXml =
            Para("The NMOS transistor of the CD4007 is used in all parts of this experiment as described.") +
            $"<w:p><w:pPr><w:jc w:val=\"center\"/></w:pPr>{AnchoredGroup(30, 2655307, 1654344, shapes)}{Run("The transistor is in")}</w:p>" +
            Para("cutoff for small gate voltages, and the output is high,", "<w:ind w:left=\"4400\" w:right=\"591\"/>") +
            Para("where K is the device constant and the dashed curve is the", "<w:ind w:left=\"76\"/>") +
            "<w:tbl><w:tblPr><w:tblW w:w=\"8640\" w:type=\"dxa\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"3962\"/><w:gridCol w:w=\"4678\"/></w:tblGrid><w:tr>" +
            $"<w:tc><w:tcPr><w:tcW w:w=\"3962\" w:type=\"dxa\"/></w:tcPr>{Para("Figure 4 - NMOS characteristic.")}</w:tc>" +
            $"<w:tc><w:tcPr><w:tcW w:w=\"4678\" w:type=\"dxa\"/></w:tcPr>{Para("boundary between the two regions.")}</w:tc></w:tr></w:tbl>" +
            Para("MOSFET Inverter");

        var glyphs = new List<PdfStyledGlyph>();
        Line(glyphs, "The NMOS transistor of the CD4007 is used in all parts of this experiment as described.", 72, 760);
        Line(glyphs, "The transistor is in", 330, 730);
        Line(glyphs, "cutoff for small gate voltages, and the output is high,", 330, 716);
        Line(glyphs, "where K is the device constant and the dashed curve is the", 330, 640);
        for (var i = 0; i < 5; i++)
            Line(glyphs, i.ToString(), 90 + 40 * i, 610, Label);
        Line(glyphs, "boundary between the two regions.", 330, 626);
        Line(glyphs, "Figure 4 - NMOS characteristic.", 72, 596);
        Line(glyphs, "MOSFET Inverter", 72, 560);

        using var dir = new TempDir();
        var path = WriteDocx(dir, "beside.docx", bodyXml);
        DocxStyleRestorer.Restore(path, new PdfStyleMap(glyphs, 1), CancellationToken.None);

        var body = LoadBody(path);
        var table = Assert.Single(body.Elements(Wn + "tbl"));
        var cells = table.Descendants(Wn + "tc").ToList();
        Assert.Equal(2, cells.Count);
        Assert.NotEmpty(cells[0].Descendants(Wp + "inline"));
        Assert.Contains("Figure 4 - NMOS characteristic.", TextOf(cells[0]), StringComparison.Ordinal);
        Assert.StartsWith("The transistor is in", TextOf(cells[1]), StringComparison.Ordinal);
        Assert.Contains("dashed curve is the boundary between the two regions.", TextOf(cells[1]), StringComparison.Ordinal);
        Assert.Empty(body.Descendants(Wp + "anchor"));
        Assert.Equal("MOSFET Inverter", TextOf(body.Elements(Wn + "p").Last()));
        var outside = body.Elements(Wn + "p").Select(TextOf).ToList();
        Assert.Equal(2, outside.Count);
        Assert.StartsWith("The NMOS", outside[0], StringComparison.Ordinal);
        AssertValid(path);
    }

    [Fact]
    public void Empty_table_cells_get_no_paragraph_spacing()
    {
        var bodyXml =
            Para("Parameters taken from the earlier experiments of this laboratory course.") +
            "<w:tbl><w:tblPr><w:tblW w:w=\"4000\" w:type=\"dxa\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"2000\"/><w:gridCol w:w=\"2000\"/></w:tblGrid><w:tr>" +
            $"<w:tc><w:tcPr><w:tcW w:w=\"2000\" w:type=\"dxa\"/></w:tcPr>{Para("Beta", "<w:spacing w:after=\"0\"/>")}</w:tc>" +
            "<w:tc><w:tcPr><w:tcW w:w=\"2000\" w:type=\"dxa\"/></w:tcPr><w:p><w:pPr><w:spacing w:after=\"160\" w:line=\"259\" w:lineRule=\"auto\"/></w:pPr></w:p></w:tc></w:tr></w:tbl>" +
            Para("End.");

        var glyphs = new List<PdfStyledGlyph>();
        Line(glyphs, "Parameters taken from the earlier experiments of this laboratory course.", 72, 700);
        Line(glyphs, "Beta", 80, 680);
        Line(glyphs, "End.", 72, 650);

        using var dir = new TempDir();
        var path = WriteDocx(dir, "cells.docx", bodyXml);
        DocxStyleRestorer.Restore(path, new PdfStyleMap(glyphs, 1), CancellationToken.None);

        var empty = LoadBody(path).Descendants(Wn + "tc").Last().Element(Wn + "p")!;
        var spacing = empty.Element(Wn + "pPr")!.Element(Wn + "spacing")!;
        Assert.Equal("0", (string?)spacing.Attribute(Wn + "after"));
        AssertValid(path);
    }
}
