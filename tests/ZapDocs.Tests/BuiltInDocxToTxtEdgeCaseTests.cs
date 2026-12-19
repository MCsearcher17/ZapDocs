using System.Text;
using DocumentFormat.OpenXml.Packaging;
using ZapDocs.Converters.BuiltIn;

namespace ZapDocs.Tests;

/// <summary>
/// Word → TXT edge cases. Each test writes a small .docx from raw WordprocessingML so the exact markup Word
/// produces (smart tags, fields, text boxes, tracked changes ...) is covered, then checks the text output.
/// </summary>
public class BuiltInDocxToTxtEdgeCaseTests
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private const string Ns =
        "xmlns:w=\"" + W + "\" " +
        "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
        "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" " +
        "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
        "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
        "xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\" " +
        "xmlns:v=\"urn:schemas-microsoft-com:vml\" " +
        "xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\" " +
        "mc:Ignorable=\"wps\"";

    private sealed record Parts(string Body, string? Numbering = null, string? Footnotes = null, string? Endnotes = null, string? Styles = null);

    private static string P(string text) => $"<w:p><w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r></w:p>";

    private static void WritePart(OpenXmlPart part, string xml)
    {
        using var s = part.GetStream(FileMode.Create, FileAccess.Write);
        var bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + xml);
        s.Write(bytes, 0, bytes.Length);
    }

    private static string CreateDocx(string path, Parts parts)
    {
        using (var doc = WordprocessingDocument.Create(path, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            WritePart(main, $"<w:document {Ns}><w:body>{parts.Body}</w:body></w:document>");
            if (parts.Numbering is not null)
                WritePart(main.AddNewPart<NumberingDefinitionsPart>(), $"<w:numbering {Ns}>{parts.Numbering}</w:numbering>");
            if (parts.Footnotes is not null)
                WritePart(main.AddNewPart<FootnotesPart>(), $"<w:footnotes {Ns}>{parts.Footnotes}</w:footnotes>");
            if (parts.Endnotes is not null)
                WritePart(main.AddNewPart<EndnotesPart>(), $"<w:endnotes {Ns}>{parts.Endnotes}</w:endnotes>");
            if (parts.Styles is not null)
                WritePart(main.AddNewPart<StyleDefinitionsPart>(), $"<w:styles {Ns}>{parts.Styles}</w:styles>");
        }
        return path;
    }

    /// <summary>Converts and returns the text with CRLF turned into "\n" (CRLF itself is checked separately).</summary>
    private static async Task<string> Convert(Parts parts)
    {
        using var dir = new TempDir();
        var input = CreateDocx(dir.Combine("in.docx"), parts);
        var output = dir.Combine("out.txt");
        await new DocxToTxtConverter().ConvertAsync(input, output, null, CancellationToken.None);
        var text = File.ReadAllText(output, Encoding.UTF8);
        Assert.False(text.Replace("\r\n", string.Empty).Contains('\n'), "Every line feed should be preceded by a carriage return.");
        Assert.False(text.Replace("\r\n", string.Empty).Contains('\r'), "No lone carriage returns expected.");
        return text.Replace("\r\n", "\n");
    }

    private static string[] Lines(string text) => text.TrimEnd('\n').Split('\n');

    // ---- inline markup ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Text_inside_smart_tags_is_kept()
    {
        var text = await Convert(new(
            "<w:p><w:r><w:t xml:space=\"preserve\">Toplantı </w:t></w:r>" +
            "<w:smartTag w:uri=\"urn:schemas-microsoft-com:office:smarttags\" w:element=\"date\">" +
            "<w:smartTagPr><w:attr w:name=\"Year\" w:val=\"2026\"/></w:smartTagPr>" +
            "<w:r><w:rPr><w:b/></w:rPr><w:t>12.12.2026</w:t></w:r>" +
            "<w:smartTag w:uri=\"urn:x\" w:element=\"place\"><w:r><w:t xml:space=\"preserve\"> İstanbul</w:t></w:r></w:smartTag>" +
            "</w:smartTag><w:r><w:t xml:space=\"preserve\"> tarihinde.</w:t></w:r></w:p>"));

        Assert.Equal("Toplantı 12.12.2026 İstanbul tarihinde.", Lines(text)[0]);
    }

    [Fact]
    public async Task Hyperlink_text_is_kept_once()
    {
        var text = await Convert(new(
            "<w:p><w:r><w:t xml:space=\"preserve\">Bkz. </w:t></w:r>" +
            "<w:hyperlink w:anchor=\"x\"><w:r><w:t>bağlantı</w:t></w:r></w:hyperlink>" +
            "<w:r><w:t>.</w:t></w:r></w:p>"));

        Assert.Equal("Bkz. bağlantı.", Lines(text)[0]);
    }

    [Fact]
    public async Task Complex_fields_keep_the_result_and_drop_the_instruction()
    {
        var text = await Convert(new(
            "<w:p><w:r><w:t xml:space=\"preserve\">Sayfa </w:t></w:r>" +
            "<w:r><w:fldChar w:fldCharType=\"begin\"/></w:r>" +
            "<w:r><w:instrText xml:space=\"preserve\"> PAGE \\* MERGEFORMAT </w:instrText></w:r>" +
            "<w:r><w:fldChar w:fldCharType=\"separate\"/></w:r>" +
            "<w:r><w:t>3</w:t></w:r>" +
            "<w:r><w:fldChar w:fldCharType=\"end\"/></w:r>" +
            "<w:r><w:t xml:space=\"preserve\"> / </w:t></w:r>" +
            "<w:fldSimple w:instr=\" NUMPAGES \"><w:r><w:t>9</w:t></w:r></w:fldSimple></w:p>"));

        Assert.Equal("Sayfa 3 / 9", Lines(text)[0]);
        Assert.DoesNotContain("PAGE", text);
        Assert.DoesNotContain("MERGEFORMAT", text);
    }

    [Fact]
    public async Task Tracked_changes_show_the_current_text()
    {
        var text = await Convert(new(
            "<w:p><w:r><w:t xml:space=\"preserve\">Bu </w:t></w:r>" +
            "<w:del w:id=\"1\" w:author=\"a\"><w:r><w:delText>eski </w:delText></w:r></w:del>" +
            "<w:ins w:id=\"2\" w:author=\"a\"><w:r><w:t xml:space=\"preserve\">yeni </w:t></w:r></w:ins>" +
            "<w:moveFrom w:id=\"3\" w:author=\"a\"><w:r><w:t>taşınan </w:t></w:r></w:moveFrom>" +
            "<w:r><w:t xml:space=\"preserve\">metin </w:t></w:r>" +
            "<w:moveTo w:id=\"4\" w:author=\"a\"><w:r><w:t>taşınan</w:t></w:r></w:moveTo></w:p>"));

        Assert.Equal("Bu yeni metin taşınan", Lines(text)[0]);
    }

    [Fact]
    public async Task Hidden_text_is_left_out()
    {
        var text = await Convert(new(
            "<w:p><w:r><w:t xml:space=\"preserve\">Görünen </w:t></w:r>" +
            "<w:r><w:rPr><w:vanish/></w:rPr><w:t>gizli </w:t></w:r>" +
            "<w:r><w:rPr><w:vanish w:val=\"0\"/></w:rPr><w:t>metin</w:t></w:r></w:p>"));

        Assert.Equal("Görünen metin", Lines(text)[0]);
    }

    [Fact]
    public async Task Special_characters_tabs_and_line_breaks()
    {
        var text = await Convert(new(
            "<w:p><w:r><w:t>A</w:t><w:tab/><w:t>B</w:t><w:ptab w:relativeTo=\"margin\" w:alignment=\"right\" w:leader=\"none\"/><w:t>C</w:t>" +
            "<w:br/><w:t>öz</w:t><w:softHyphen/><w:t>gür</w:t><w:noBreakHyphen/><w:t>lük</w:t>" +
            "<w:cr/><w:t xml:space=\"preserve\">  boşluk  </w:t></w:r></w:p>"));

        Assert.Equal(new[] { "A\tB\tC", "özgür-lük", "  boşluk  " }, Lines(text));
    }

    [Fact]
    public async Task Math_text_is_kept()
    {
        var text = await Convert(new(
            "<w:p><w:r><w:t xml:space=\"preserve\">Formül: </w:t></w:r>" +
            "<m:oMath><m:r><m:t>a+b=c</m:t></m:r></m:oMath></w:p>"));

        Assert.Equal("Formül: a+b=c", Lines(text)[0]);
    }

    // ---- page breaks ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Page_break_inside_a_paragraph_does_not_glue_words_together()
    {
        var text = await Convert(new(
            "<w:p><w:r><w:t>Birinci</w:t><w:br w:type=\"page\"/><w:t>İkinci</w:t></w:r></w:p>" +
            "<w:p><w:r><w:br w:type=\"page\"/><w:t>Üçüncü</w:t></w:r></w:p>"));

        var lines = Lines(text);
        Assert.DoesNotContain("Birinciİkinci", text);
        Assert.Equal("Birinci", lines[0]);
        Assert.Contains("İkinci", lines);
        Assert.Contains("Üçüncü", lines);
        Assert.True(Array.IndexOf(lines, "İkinci") < Array.IndexOf(lines, "Üçüncü"));
    }

    // ---- lists ----------------------------------------------------------------------------------------------------

    private const string DecimalList =
        "<w:abstractNum w:abstractNumId=\"0\">" +
        "<w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.\"/></w:lvl>" +
        "<w:lvl w:ilvl=\"1\"><w:start w:val=\"1\"/><w:numFmt w:val=\"lowerLetter\"/><w:lvlText w:val=\"%1.%2)\"/></w:lvl>" +
        "</w:abstractNum>" +
        "<w:abstractNum w:abstractNumId=\"1\"><w:lvl w:ilvl=\"0\"><w:numFmt w:val=\"bullet\"/><w:lvlText w:val=\"\uF0B7\"/></w:lvl></w:abstractNum>";

    private static string Li(int numId, int level, string text) =>
        $"<w:p><w:pPr><w:numPr><w:ilvl w:val=\"{level}\"/><w:numId w:val=\"{numId}\"/></w:numPr></w:pPr><w:r><w:t>{text}</w:t></w:r></w:p>";

    [Fact]
    public async Task Multi_level_numbered_and_bullet_lists()
    {
        var text = await Convert(new(
            Li(1, 0, "Bir") + Li(1, 1, "Alt") + Li(1, 1, "Alt2") + Li(1, 0, "İki") + Li(1, 1, "Yeni alt") + Li(2, 0, "Madde"),
            Numbering: DecimalList +
                "<w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>" +
                "<w:num w:numId=\"2\"><w:abstractNumId w:val=\"1\"/></w:num>"));

        Assert.Equal(new[] { "1. Bir", "  1.a) Alt", "  1.b) Alt2", "2. İki", "  2.a) Yeni alt", "• Madde" }, Lines(text));
    }

    [Fact]
    public async Task Lists_sharing_an_abstract_list_continue_unless_restarted()
    {
        var text = await Convert(new(
            Li(1, 0, "a") + Li(1, 0, "b") + P("ara") + Li(2, 0, "c") + Li(3, 0, "d") + Li(3, 0, "e"),
            Numbering: DecimalList +
                "<w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>" +
                "<w:num w:numId=\"2\"><w:abstractNumId w:val=\"0\"/></w:num>" +
                "<w:num w:numId=\"3\"><w:abstractNumId w:val=\"0\"/><w:lvlOverride w:ilvl=\"0\"><w:startOverride w:val=\"1\"/></w:lvlOverride></w:num>"));

        Assert.Equal(new[] { "1. a", "2. b", "ara", "3. c", "1. d", "2. e" }, Lines(text));
    }

    [Fact]
    public async Task List_defined_through_numStyleLink_is_numbered()
    {
        var styles =
            "<w:style w:type=\"numbering\" w:styleId=\"Liste1\"><w:name w:val=\"Liste1\"/>" +
            "<w:pPr><w:numPr><w:numId w:val=\"5\"/></w:numPr></w:pPr></w:style>";
        var numbering =
            "<w:abstractNum w:abstractNumId=\"7\"><w:styleLink w:val=\"Liste1\"/>" +
            "<w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"upperRoman\"/><w:lvlText w:val=\"%1.\"/></w:lvl></w:abstractNum>" +
            "<w:abstractNum w:abstractNumId=\"8\"><w:numStyleLink w:val=\"Liste1\"/></w:abstractNum>" +
            "<w:num w:numId=\"5\"><w:abstractNumId w:val=\"7\"/></w:num>" +
            "<w:num w:numId=\"6\"><w:abstractNumId w:val=\"8\"/></w:num>";

        var text = await Convert(new(Li(6, 0, "Giriş") + Li(6, 0, "Sonuç"), Numbering: numbering, Styles: styles));

        Assert.Equal(new[] { "I. Giriş", "II. Sonuç" }, Lines(text));
    }

    [Fact]
    public async Task Level_override_definition_is_used()
    {
        var text = await Convert(new(
            Li(4, 0, "x") + Li(4, 0, "y"),
            Numbering: DecimalList +
                "<w:num w:numId=\"4\"><w:abstractNumId w:val=\"0\"/><w:lvlOverride w:ilvl=\"0\">" +
                "<w:lvl w:ilvl=\"0\"><w:start w:val=\"5\"/><w:numFmt w:val=\"upperLetter\"/><w:lvlText w:val=\"(%1)\"/></w:lvl>" +
                "</w:lvlOverride></w:num>"));

        Assert.Equal(new[] { "(E) x", "(F) y" }, Lines(text));
    }

    // ---- tables ---------------------------------------------------------------------------------------------------

    private static string Tc(string inner, int span = 1) =>
        "<w:tc>" + (span > 1 ? $"<w:tcPr><w:gridSpan w:val=\"{span}\"/></w:tcPr>" : string.Empty) + inner + "</w:tc>";

    [Fact]
    public async Task Tables_with_merged_cells_content_controls_and_multi_paragraph_cells()
    {
        var text = await Convert(new(
            "<w:tbl><w:tblGrid><w:gridCol w:w=\"2000\"/><w:gridCol w:w=\"2000\"/><w:gridCol w:w=\"2000\"/></w:tblGrid>" +
            "<w:tr>" + Tc(P("Ad")) + Tc(P("Şehir")) + Tc(P("Not")) + "</w:tr>" +
            "<w:tr>" + Tc(P("Başlık"), span: 2) + Tc(P("x")) + "</w:tr>" +
            "<w:sdt><w:sdtContent><w:tr>" + Tc(P("Ayşe")) +
            "<w:sdt><w:sdtContent>" + Tc(P("İzmir")) + "</w:sdtContent></w:sdt>" + Tc(P("9") + P("2")) + "</w:tr></w:sdtContent></w:sdt>" +
            "</w:tbl>" + P("Son")));

        Assert.Equal(new[] { "Ad\tŞehir\tNot", "Başlık\t\tx", "Ayşe\tİzmir\t9 2", "Son" }, Lines(text));
    }

    // ---- text boxes -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Text_box_text_appears_once_even_with_a_VML_fallback()
    {
        var box = "<w:txbxContent>" + P("Kutu metni") + "</w:txbxContent>";
        var text = await Convert(new(
            "<w:p><w:r><w:t>Önce</w:t></w:r><w:r><mc:AlternateContent>" +
            "<mc:Choice Requires=\"wps\"><w:drawing><wp:anchor distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\" simplePos=\"0\" relativeHeight=\"1\" behindDoc=\"0\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\">" +
            "<wp:simplePos x=\"0\" y=\"0\"/><wp:positionH relativeFrom=\"column\"><wp:posOffset>0</wp:posOffset></wp:positionH>" +
            "<wp:positionV relativeFrom=\"paragraph\"><wp:posOffset>0</wp:posOffset></wp:positionV>" +
            "<wp:extent cx=\"914400\" cy=\"457200\"/><wp:wrapNone/><wp:docPr id=\"1\" name=\"Metin Kutusu 1\"/>" +
            "<a:graphic><a:graphicData uri=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\">" +
            "<wps:wsp><wps:txbx>" + box + "</wps:txbx><wps:bodyPr/></wps:wsp></a:graphicData></a:graphic></wp:anchor></w:drawing></mc:Choice>" +
            "<mc:Fallback><w:pict><v:shape style=\"width:72pt;height:36pt\"><v:textbox>" + box + "</v:textbox></v:shape></w:pict></mc:Fallback>" +
            "</mc:AlternateContent></w:r><w:r><w:t xml:space=\"preserve\"> sonra</w:t></w:r></w:p>"));

        Assert.Equal(new[] { "Önce sonra", "Kutu metni" }, Lines(text));
    }

    [Fact]
    public async Task VML_only_text_box_is_read()
    {
        var text = await Convert(new(
            "<w:p><w:r><w:pict><v:shape style=\"width:72pt;height:36pt\"><v:textbox><w:txbxContent>" +
            P("Eski kutu") + "</w:txbxContent></v:textbox></v:shape></w:pict></w:r></w:p>"));

        Assert.Equal(new[] { "Eski kutu" }, Lines(text));
    }

    // ---- notes ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Footnotes_and_endnotes_are_marked_and_listed_at_the_end()
    {
        const string sep =
            "<w:footnote w:type=\"separator\" w:id=\"-1\"><w:p><w:r><w:separator/></w:r></w:p></w:footnote>" +
            "<w:footnote w:type=\"continuationSeparator\" w:id=\"0\"><w:p><w:r><w:continuationSeparator/></w:r></w:p></w:footnote>";
        var text = await Convert(new(
            "<w:p><w:r><w:t>Metin</w:t></w:r><w:r><w:rPr><w:rStyle w:val=\"FootnoteReference\"/></w:rPr><w:footnoteReference w:id=\"2\"/></w:r>" +
            "<w:r><w:t xml:space=\"preserve\"> ve </w:t></w:r><w:r><w:footnoteReference w:id=\"1\"/></w:r>" +
            "<w:r><w:t xml:space=\"preserve\"> son</w:t></w:r><w:r><w:endnoteReference w:id=\"1\"/></w:r></w:p>",
            Footnotes: sep +
                "<w:footnote w:id=\"1\"><w:p><w:r><w:footnoteRef/></w:r><w:r><w:t xml:space=\"preserve\"> İkinci dipnot.</w:t></w:r></w:p></w:footnote>" +
                "<w:footnote w:id=\"2\"><w:p><w:r><w:footnoteRef/></w:r><w:r><w:t xml:space=\"preserve\"> Birinci dipnot (ğüşıöç).</w:t></w:r></w:p></w:footnote>",
            Endnotes:
                "<w:endnote w:id=\"1\"><w:p><w:r><w:endnoteRef/></w:r><w:r><w:t xml:space=\"preserve\"> Son not.</w:t></w:r></w:p></w:endnote>"));

        var lines = Lines(text);
        Assert.Equal("Metin[1] ve [2] son[i]", lines[0]);
        Assert.Equal(new[] { "[1] Birinci dipnot (ğüşıöç).", "[2] İkinci dipnot.", "[i] Son not." }, lines[^3..]);
        Assert.DoesNotContain("separator", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Document_without_notes_has_no_note_section()
    {
        var text = await Convert(new(P("Yalnız metin")));
        Assert.Equal(new[] { "Yalnız metin" }, Lines(text));
    }

    // ---- encoding -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Turkish_and_other_unicode_text_survives_with_a_single_BOM()
    {
        using var dir = new TempDir();
        var input = CreateDocx(dir.Combine("tr.docx"), new(
            P("ÇĞİÖŞÜ çğıöşü â î û") + P("Emoji 😀 ve € işareti") + P("\uFEFFBaşta BOM karakteri")));
        var output = dir.Combine("tr.txt");

        await new DocxToTxtConverter().ConvertAsync(input, output, null, CancellationToken.None);

        var bytes = File.ReadAllBytes(output);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var text = new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3);
        Assert.Contains("ÇĞİÖŞÜ çğıöşü â î û\r\n", text);
        Assert.Contains("Emoji 😀 ve € işareti\r\n", text);
        Assert.False(text.StartsWith('\uFEFF'), "Only one byte order mark expected at the start of the file.");
    }

    [Fact]
    public async Task C1_control_characters_are_removed()
    {
        var text = await Convert(new(P("a\u0081b\u009Fc")));
        Assert.Equal("abc", Lines(text)[0]);
    }
}
