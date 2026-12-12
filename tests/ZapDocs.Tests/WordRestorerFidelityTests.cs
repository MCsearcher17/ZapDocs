using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Xunit.Abstractions;
using ZapDocs.Converters.PdfStyle;
using ZapDocs.Converters.Word;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace ZapDocs.Tests;

/// <summary>The Word engine runs the restorer after Word saves the DOCX. Skipped when Microsoft Word is not installed.</summary>
[Collection("Word")]
public class WordRestorerFidelityTests
{
    /// <summary>Longer than the engine's own watchdogs (90 s start + 120/300 s per file), so those fire first.</summary>
    private static readonly TimeSpan WordTimeout = TimeSpan.FromMinutes(7);

    private readonly ITestOutputHelper _output;

    public WordRestorerFidelityTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task Word_latex_sample_keeps_times_new_roman_bold_headings_gaps_and_subscripts_after_restore()
    {
        if (!WordDetector.IsInstalled())
        {
            _output.WriteLine("Microsoft Word is not installed; skipping this Word fidelity test.");
            return;
        }

        using var dir = new TempDir();
        var output = dir.Combine("latex-word.docx");

        await TestSetup.WithTimeout(
            new WordPdfToDocxConverter().ConvertAsync(Samples.Path("latex-sample.pdf"), output, null, CancellationToken.None),
            WordTimeout, "Word PDF → DOCX (latex sample)");

        Assert.True(File.Exists(output), "The DOCX output should exist.");
        FidelityAssert.AssertLatexSampleDocx(output, FidelityAssert.TimesNewRoman, titleHalfPoints: 34, headingPt: 14.5);
    }
}

/// <summary>The restorer alone, on a DOCX built here (Calibri runs without bold). Does not need Microsoft Word.</summary>
public class DocxStyleRestorerFidelityTests
{
    [Fact]
    public void Restore_turns_calibri_runs_into_the_pdf_title_body_and_name_without_word()
    {
        using var dir = new TempDir();
        var docx = dir.Combine("calibri.docx");
        BuildCalibriDocx(docx);
        var map = PdfStyleExtractor.Extract(Samples.Path("latex-sample.pdf"), CancellationToken.None);

        var report = DocxStyleRestorer.Restore(docx, map, CancellationToken.None);

        Assert.True(report.MatchRatio > 0.9,
            $"The restorer should follow the document; match ratio {report.MatchRatio:P0} ({report.MatchedChars} of {report.TotalChars} characters).");

        var chars = DocxStyleInspector.Read(docx);

        var title = FidelityAssert.DocxPhrase(chars, "Adjustable Linear DC Power Supply");
        FidelityAssert.AssertStyles("title", title, c => c.Style,
            s => s.Family == FidelityAssert.TimesNewRoman && s.Bold && s.HalfPoints == 34,
            "Times New Roman, bold, w:sz 34");

        var body = FidelityAssert.DocxPhrase(chars, "Design, simulate, build and test");
        FidelityAssert.AssertStyles("body", body, c => c.Style,
            s => s.Family == FidelityAssert.TimesNewRoman && s.HalfPoints == 22 && !s.Bold,
            "Times New Roman, w:sz 22, not bold");

        var text = TestHelpers.ReadDocxText(docx);
        Assert.True(text.Contains("ALTINTAŞ", StringComparison.Ordinal),
            $"The run 'ALTINTAS¸' should become 'ALTINTAŞ'; the DOCX text is '{text}'.");
        Assert.False(text.Contains("ALTINTAS¸", StringComparison.Ordinal),
            "The split 'S' + spacing cedilla should not remain in the DOCX text.");
    }

    [Fact]
    public void Restore_widens_tight_table_column_unwraps_thin_rule_and_drops_calibri_scaling()
    {
        using var dir = new TempDir();
        var docx = dir.Combine("layout.docx");
        BuildLayoutDocx(docx);
        var map = PdfStyleExtractor.Extract(Samples.Path("latex-sample.pdf"), CancellationToken.None);

        var report = DocxStyleRestorer.Restore(docx, map, CancellationToken.None);
        Assert.True(report.MatchRatio > 0.9,
            $"The restorer should follow the document; match ratio {report.MatchRatio:P0} ({report.MatchedChars} of {report.TotalChars} characters).");

        XDocument xml;
        using (var package = WordprocessingDocument.Open(docx, false))
        using (var stream = package.MainDocumentPart!.GetStream())
            xml = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        XNamespace wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";

        // 1. "Allowed change of V_O" is one PDF line: its column must be wide enough for it in Times New Roman.
        var cols = xml.Descendants(w + "gridCol").Select(g => int.Parse((string)g.Attribute(w + "w")!)).ToList();
        Assert.Equal(2, cols.Count);
        Assert.True(cols[1] > 2065, $"The second column should be widened from 2065 twips; it is {cols[1]}.");
        var cellWidth = int.Parse((string)xml.Descendants(w + "tcW").Skip(1).First().Attribute(w + "w")!);
        Assert.Equal(cols[1], cellWidth);
        var tableWidth = int.Parse((string)xml.Descendants(w + "tblW").First().Attribute(w + "w")!);
        Assert.Equal(cols[0] + cols[1], tableWidth);

        // 2. The thin rule no longer wraps text, so the header text stays above it.
        var anchor = xml.Descendants(wp + "anchor").Single();
        Assert.NotNull(anchor.Element(wp + "wrapNone"));
        Assert.Null(anchor.Element(wp + "wrapSquare"));

        // 3. Word's Calibri-fitted horizontal scaling and character spacing are gone from restyled runs.
        Assert.Empty(xml.Descendants(w + "rPr").Elements(w + "w"));
        Assert.Empty(xml.Descendants(w + "rPr").Elements(w + "spacing"));
    }

    /// <summary>
    /// Mimics Word's PDF Reflow output for latex-sample.pdf: a two-column table sized for Calibri
    /// (759/2065 twips), a 0.4 pt rule anchored with square wrapping, and runs stretched with w:w / w:spacing.
    /// </summary>
    private static void BuildLayoutDocx(string path)
    {
        const string calibri = "<w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:cs=\"Calibri\"/>";
        static string Run(string text, string extra = "") =>
            $"<w:r><w:rPr>{calibri}<w:w w:val=\"96\"/><w:spacing w:val=\"4\"/><w:sz w:val=\"22\"/>{extra}</w:rPr>" +
            $"<w:t xml:space=\"preserve\">{text}</w:t></w:r>";
        static string Cell(int width, string runs) =>
            $"<w:tc><w:tcPr><w:tcW w:w=\"{width}\" w:type=\"dxa\"/></w:tcPr><w:p>{runs}</w:p></w:tc>";

        const string rule =
            "<w:r><w:drawing><wp:anchor distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\" simplePos=\"0\" relativeHeight=\"1\" " +
            "behindDoc=\"0\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\"><wp:simplePos x=\"0\" y=\"0\"/>" +
            "<wp:positionH relativeFrom=\"page\"><wp:posOffset>914400</wp:posOffset></wp:positionH>" +
            "<wp:positionV relativeFrom=\"page\"><wp:posOffset>478219</wp:posOffset></wp:positionV>" +
            "<wp:extent cx=\"5975997\" cy=\"5055\"/><wp:effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/>" +
            "<wp:wrapSquare wrapText=\"bothSides\"/><wp:docPr id=\"1\" name=\"Rule\"/>" +
            "<a:graphic xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">" +
            "<a:graphicData uri=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\"/></a:graphic>" +
            "</wp:anchor></w:drawing></w:r>";

        var body =
            $"<w:p>{rule}{Run("Adjustable Linear DC")}{Run(" ")}{Run("Power Supply")}</w:p>" +
            $"<w:p>{Run("Design, simulate, build and test a linear DC power supply that runs from the 230 V rms / 50 Hz mains.")}</w:p>" +
            "<w:tbl><w:tblPr><w:tblW w:w=\"2824\" w:type=\"dxa\"/></w:tblPr>" +
            "<w:tblGrid><w:gridCol w:w=\"759\"/><w:gridCol w:w=\"2065\"/></w:tblGrid>" +
            "<w:tr>" + Cell(759, Run("N")) +
            Cell(2065, Run("Allowed change of V") + Run("O", "<w:vertAlign w:val=\"subscript\"/>")) + "</w:tr>" +
            "</w:tbl><w:p/>";

        var xml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
            "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\">" +
            $"<w:body>{body}</w:body></w:document>";

        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = document.AddMainDocumentPart();
        using var stream = main.GetStream(FileMode.Create, FileAccess.Write);
        var bytes = System.Text.Encoding.UTF8.GetBytes(xml);
        stream.Write(bytes, 0, bytes.Length);
    }

    /// <summary>A three-paragraph DOCX in Calibri without bold, with the texts of latex-sample.pdf.</summary>
    private static void BuildCalibriDocx(string path)
    {
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = document.AddMainDocumentPart();

        var stylesPart = main.AddNewPart<StyleDefinitionsPart>();
        stylesPart.Styles = new W.Styles(
            new W.Style(new W.StyleName { Val = "Normal" }) { Type = W.StyleValues.Paragraph, StyleId = "Normal" },
            new W.Style(new W.StyleName { Val = "heading 1" }) { Type = W.StyleValues.Paragraph, StyleId = "Heading1" });

        main.Document = new W.Document(new W.Body(
            CalibriParagraph("Heading1", "Adjustable Linear DC Power Supply"),
            CalibriParagraph("Normal", "Design, simulate, build and test a linear DC power supply that runs from the 230 V rms / 50 Hz mains."),
            CalibriParagraph("Normal", "Mert ALTINTAS¸")));
        main.Document.Save();
    }

    private static W.Paragraph CalibriParagraph(string styleId, string text)
    {
        var properties = new W.ParagraphProperties
        {
            ParagraphStyleId = new W.ParagraphStyleId { Val = styleId },
        };
        var runProperties = new W.RunProperties(
            new W.RunFonts { Ascii = "Calibri", HighAnsi = "Calibri", ComplexScript = "Calibri" },
            new W.FontSize { Val = "22" });
        var run = new W.Run(runProperties, new W.Text(text) { Space = SpaceProcessingModeValues.Preserve });
        return new W.Paragraph(properties, run);
    }
}
