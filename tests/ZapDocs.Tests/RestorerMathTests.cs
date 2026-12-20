using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using ZapDocs.Converters.PdfStyle;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace ZapDocs.Tests;

/// <summary>
/// LaTeX display equations: Word's PDF reflow splits a fraction into a numerator line, a main line with tabs and a
/// denominator line and drops the subscripts. The restorer reads the equation back from the PDF glyph positions and
/// the fraction bar and writes it as Office Math; subscripts in running text get w:vertAlign from the PDF.
/// </summary>
public class RestorerMathTests
{
    private static readonly XNamespace M = "http://schemas.openxmlformats.org/officeDocument/2006/math";
    private static readonly XNamespace Wn = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private static readonly PdfTextStyle Text = new("Times New Roman", 10, false, false);
    private static readonly PdfTextStyle Var = new("Times New Roman", 10, false, true);
    private static readonly PdfTextStyle Sub = new("Times New Roman", 7.4, false, true);
    private static readonly PdfTextStyle Sym = new("Cambria Math", 10, false, false);

    private const string Before = "In the forward active region the circuit of the figure gives";
    private const string After = "for the input above the knee the transistor conducts and the output falls";

    /// <summary>Glyph writer: left to right on one baseline, gaps as given.</summary>
    private sealed class Line(List<PdfStyledGlyph> glyphs, double x, double baseline)
    {
        private bool _first = true;
        private bool _gap;

        public double X { get; private set; } = x;

        public Line Put(string text, PdfTextStyle style, double dy = 0, int script = 0, double advance = 5)
        {
            foreach (var c in text)
            {
                if (c == ' ')
                {
                    X += 2.5;
                    _gap = true;
                    continue;
                }
                glyphs.Add(new PdfStyledGlyph(c.ToString(), style, 1, X, baseline + dy, advance * style.SizePt / 10, _gap, _first, script));
                X += advance * style.SizePt / 10;
                _first = false;
                _gap = false;
            }
            return this;
        }

        public Line Skip(double dx)
        {
            X += dx;
            _gap = true;
            return this;
        }

        /// <summary>A small gap that the extractor would not call a word gap (TeX's math spacing).</summary>
        public Line Nudge(double dx)
        {
            X += dx;
            return this;
        }

        public Line At(double x)
        {
            X = x;
            return this;
        }
    }

    /// <summary>
    /// One page: a text line, the display equation v_OUT = V_CC − β_F R_C/R_B (v_IN − V_f) numbered (9-3), and a text
    /// line with the subscript v_IN. Glyphs in TeX content order: main line up to β_F, numerator, denominator, rest.
    /// </summary>
    private static PdfStyleMap Map()
    {
        var g = new List<PdfStyledGlyph>();
        new Line(g, 72, 720).Put(Before, Text);
        for (var row = 0; row < 3; row++)
            new Line(g, 72, 708 - 12 * row).Put("Body text that fills the column from the left margin to the right one", Text);

        var eq = new Line(g, 230, 660);
        eq.Put("v", Var).Put("OUT", Sub, -1.5, -1).Skip(3).Put("=", Sym).Skip(3).Put("V", Var).Put("CC", Sub, -1.5, -1)
            .Skip(2).Put("−", Sym).Skip(2).Put("β", Var).Put("F", Sub, -1.5, -1);
        var barLeft = eq.X + 1;
        new Line(g, barLeft, 666.8).Put("R", Var).Put("C", Sub, -1.5, -1);
        new Line(g, barLeft, 653.2).Put("R", Var).Put("B", Sub, -1.5, -1);
        var barRight = barLeft + 10;
        eq.At(barRight + 1.5).Put("(", Text).Put("v", Var).Put("IN", Sub, -1.5, -1).Skip(2).Put("−", Sym).Skip(2)
            .Put("V", Var).Put("f", Sub, -1.5, -1).Put(")", Text);
        eq.At(500).Put("(9-3)", Text);

        var after = new Line(g, 72, 630);
        after.Put("for the input v", Text).Put("IN", Sub, -1.5, -1).Skip(2.5).Put("above the knee the transistor conducts and the output falls", Text);

        var rules = new List<PdfHorizontalRule> { new(1, barLeft, barRight, 662.5) };
        return new PdfStyleMap(g, 1, rules);
    }

    private static W.Run R(string text, bool sub = false)
    {
        var run = new W.Run(new W.Text(text) { Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve });
        if (sub)
            run.PrependChild(new W.RunProperties(new W.VerticalTextAlignment { Val = W.VerticalPositionValues.Subscript }));
        return run;
    }

    private static W.Run Tab() => new(new W.TabChar());

    /// <summary>What Word's PDF reflow writes: numerator line, main line with tabs (no subscripts), denominator line.</summary>
    private static string WriteWordLikeDocx(TempDir dir)
    {
        var path = dir.Combine("reflow-math.docx");
        using (var doc = WordprocessingDocument.Create(path, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new W.Body();
            body.Append(new W.Paragraph(R(Before)));
            for (var row = 0; row < 3; row++)
                body.Append(new W.Paragraph(R("Body text that fills the column from the left margin to the right one")));
            body.Append(new W.Paragraph(Tab(), R("R"), R("C", true)));
            body.Append(new W.Paragraph(Tab(), R("vOUT = VCC −βF"), Tab(), R("(vIN −Vf )"), Tab(), R("(9-3)")));
            body.Append(new W.Paragraph(Tab(), R("R"), R("B", true)));
            body.Append(new W.Paragraph(R("for the input vIN above the knee the transistor conducts and the output falls")));
            body.Append(new W.SectionProperties(
                new W.PageSize { Width = 11906, Height = 16838 },
                new W.PageMargin { Left = 1134, Right = 1134, Top = 1134, Bottom = 1134 }));
            main.Document = new W.Document(body);
            main.Document.Save();
        }
        return path;
    }

    private static XElement ReadBody(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        using var s = zip.GetEntry("word/document.xml")!.Open();
        return XDocument.Load(s).Root!.Element(Wn + "body")!;
    }

    [Fact]
    public void Reader_rebuilds_fraction_subscripts_and_equation_number()
    {
        var blocks = PdfMathReader.Read(Map());

        var block = Assert.Single(blocks);
        var row = Assert.Single(block.Rows);
        Assert.Equal("(9-3)", row.Number);
        // The gaps around the fraction read as TeX's thin spaces.
        Assert.Equal("v_{OUT}=V_{CC}−β_{F} frac{R_{C}}{R_{B}} (v_{IN}−V_{f})", PdfMathReader.Linear(row.Content));
    }

    /// <summary>Samples/latex-math.pdf: pdflatex + mathptmx, the fonts of the user's lab reports (Ω is the ohm sign U+2126).</summary>
    [Fact]
    public void Reader_reads_real_latex_equations_and_skips_the_table()
    {
        var map = PdfStyleExtractor.Extract(Samples.Path("latex-math.pdf"), CancellationToken.None);
        var rows = PdfMathReader.Read(map).Where(b => !b.Inline).SelectMany(b => b.Rows)
            .Select(r => PdfMathReader.Linear(r.Content) + (r.Number is null ? string.Empty : " " + r.Number))
            .Select(t => t.Replace(" ", string.Empty, StringComparison.Ordinal)) // gaps are checked elsewhere
            .ToList();

        Assert.Equal(
        [
            "v_{OUT}=V_{CC}−β_{F}frac{R_{C}}{R_{B}}(v_{IN}−V_{f})(9-1)",
            "V_{CE}=V_{T}lnfrac{β_{F}[(β_{R}+1)I_{B}+I_{C}]}{β_{R}(β_{F}I_{B}−I_{C})},I_{S}e^{V_{BE}/V_{T}}=frac{β_{F}[(β_{R}+1)I_{B}+I_{C}]}{β_{F}+β_{R}+1}(9-2)",
            "I_{C}=frac{5−4.95}{1k\u2126}=0.05mA,V_{BE}=0.02585lnfrac{0.05×10^{−3}}{10^{−16}}=0.6964V",
            "v_{IN}=0.5\u00B5A×100k\u2126+0.6964=0.7464V",
            "v_{IN}=V_{TR}+sqrt{frac{2I_{D}}{K}}+v_{OUT}^{2}(9-3)",
            "V_{out,pp}=5−0.1724=4.8276V,Gain=−frac{4.8276}{6}=−0.8046",
        ], rows);
    }

    /// <summary>
    /// TeX's spacing in a display equation: thin spaces before a unit and around \ln, a quad between two formulas,
    /// nothing extra around operators (Word spaces those itself); a \tfrac stays small.
    /// </summary>
    [Fact]
    public void Reader_keeps_latex_spacing_and_text_size_fractions()
    {
        var map = PdfStyleExtractor.Extract(Samples.Path("latex-math.pdf"), CancellationToken.None);
        var blocks = PdfMathReader.Read(map);
        var rows = blocks.Where(b => !b.Inline).SelectMany(b => b.Rows).ToList();

        var gain = rows.Single(r => PdfMathReader.Linear(r.Content).StartsWith("V_{out,pp}", StringComparison.Ordinal));
        var items = gain.Content.Items;
        string Text(int i) => items[i] switch { MathGlyph g => g.Text, MathSpace sp => sp.Text, _ => "#" };
        var all = string.Concat(Enumerable.Range(0, items.Count).Select(Text));
        Assert.Contains("4.8276\u2006V,\u2003Gain=−#=−0.8046", all, StringComparison.Ordinal);
        Assert.Contains("=5−0.1724=", all, StringComparison.Ordinal);
        var tfrac = Assert.Single(items.OfType<MathFraction>());
        Assert.InRange(tfrac.Scale, 0.6, 0.85);

        var ln = rows.Single(r => PdfMathReader.Linear(r.Content).Contains("0.6964 V", StringComparison.Ordinal)
                                  && PdfMathReader.Linear(r.Content).StartsWith("I_{C}", StringComparison.Ordinal));
        Assert.Contains("0.02585 ln frac", PdfMathReader.Linear(ln.Content), StringComparison.Ordinal);

        // The root inside the line of text is read as an inline formula.
        var inline = Assert.Single(blocks, b => b.Inline);
        Assert.IsType<MathRadical>(Assert.Single(Assert.Single(inline.Rows).Content.Items));
    }

    [Fact]
    public void Reader_does_not_take_table_rules_for_fraction_bars()
    {
        var map = PdfStyleExtractor.Extract(Samples.Path("latex-sample.pdf"), CancellationToken.None);
        Assert.Empty(PdfMathReader.Read(map));
    }

    [Fact]
    public void Reader_ignores_plain_text_pages()
    {
        var g = new List<PdfStyledGlyph>();
        for (var row = 0; row < 6; row++)
            new Line(g, 72, 720 - 12 * row).Put("Plain text with v = 5 and a few words on every single line here", Text);

        Assert.Empty(PdfMathReader.Read(new PdfStyleMap(g, 1)));
    }

    [Fact]
    public void Restorer_replaces_word_pieces_with_office_math()
    {
        using var dir = new TempDir();
        var path = WriteWordLikeDocx(dir);

        var report = DocxStyleRestorer.Restore(path, Map(), CancellationToken.None);
        Assert.True(report.MatchRatio > 0.9, $"match ratio {report.MatchRatio}");

        var body = ReadBody(path);
        var math = Assert.Single(body.Descendants(M + "oMath"));
        var frac = Assert.Single(math.Descendants(M + "f"));
        Assert.Equal("RC", string.Concat(frac.Element(M + "num")!.Descendants(M + "t").Select(t => t.Value)));
        Assert.Equal("RB", string.Concat(frac.Element(M + "den")!.Descendants(M + "t").Select(t => t.Value)));
        Assert.Contains(math.Descendants(M + "sSub"), s => string.Concat(s.Element(M + "sub")!.Descendants(M + "t").Select(t => t.Value)) == "OUT");

        // The number sits on a right tab of the equation paragraph.
        var eqPara = math.Parent!;
        Assert.Contains(eqPara.Elements(Wn + "r").SelectMany(r => r.Elements(Wn + "t")), t => t.Value == "(9-3)");
        Assert.Contains(eqPara.Descendants(Wn + "tab"), t => (string?)t.Attribute(Wn + "val") == "right");

        // Word's pieces are gone, the text around the equation stays, in order.
        var texts = body.Elements(Wn + "p")
            .Select(p => string.Concat(p.Elements(Wn + "r").SelectMany(r => r.Elements(Wn + "t")).Select(t => t.Value)))
            .Where(t => t.Length > 0 && !t.StartsWith("Body text", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(3, texts.Count);
        Assert.StartsWith("In the forward", texts[0]);
        Assert.Equal("(9-3)", texts[1]);
        Assert.StartsWith("for the input", texts[2]);
        Assert.DoesNotContain(body.Descendants(Wn + "t"), t => t.Value.Contains("VCC", StringComparison.Ordinal));

        using var doc = WordprocessingDocument.Open(path, false);
        var errors = new OpenXmlValidator().Validate(doc).Select(e => e.Description).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    [Fact]
    public void Restorer_lowers_subscripts_that_word_left_on_the_baseline()
    {
        using var dir = new TempDir();
        var path = WriteWordLikeDocx(dir);

        DocxStyleRestorer.Restore(path, Map(), CancellationToken.None);

        var body = ReadBody(path);
        var last = body.Elements(Wn + "p").Last(p => p.Descendants(Wn + "t").Any());
        var subscripts = last.Elements(Wn + "r")
            .Where(r => (string?)r.Element(Wn + "rPr")?.Element(Wn + "vertAlign")?.Attribute(Wn + "val") == "subscript")
            .Select(r => string.Concat(r.Elements(Wn + "t").Select(t => t.Value)).Trim())
            .ToList();
        Assert.Equal(["IN"], subscripts);

        // A subscript keeps the line's size: Word shrinks it itself.
        var sub = last.Elements(Wn + "r").First(r => r.Element(Wn + "rPr")?.Element(Wn + "vertAlign") != null);
        Assert.Equal("20", (string?)sub.Element(Wn + "rPr")!.Element(Wn + "sz")!.Attribute(Wn + "val"));
    }

    private static string WriteDocx(TempDir dir, string name, params W.Paragraph[] paragraphs)
    {
        var path = dir.Combine(name);
        using (var doc = WordprocessingDocument.Create(path, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            var body = new W.Body();
            foreach (var p in paragraphs)
                body.Append(p);
            body.Append(new W.SectionProperties(
                new W.PageSize { Width = 11906, Height = 16838 },
                new W.PageMargin { Left = 1134, Right = 1134, Top = 1134, Bottom = 1134 }));
            main.Document = new W.Document(body);
            main.Document.Save();
        }
        return path;
    }

    private static string Texts(XElement p) => string.Concat(p.Descendants(Wn + "t").Select(t => t.Value));

    /// <summary>
    /// "0.5 µA × 10 kΩ + 0.69": TeX's operator and unit spacing is narrower than a word space, and Word's reflow
    /// drops it ("0.5µA×10kΩ+0.69"). The restorer puts the spaces back.
    /// </summary>
    [Fact]
    public void Restorer_puts_back_the_spaces_of_math_in_running_text()
    {
        var g = new List<PdfStyledGlyph>();
        for (var row = 0; row < 4; row++)
            new Line(g, 72, 720 - 12 * row).Put("Body text that fills the column from the left margin to the right one", Text);
        new Line(g, 72, 660).Put("so the input is ", Text).Put("v", Var).Put("IN", Sub, -1.5, -1).Skip(2.8).Put("=", Sym).Skip(2.8)
            .Put("0.5", Text).Nudge(1.2).Put("µA", Text).Nudge(1.4).Put("×", Sym).Nudge(1.4).Put("10", Text).Nudge(1.1)
            .Put("kΩ", Text).Nudge(1.4).Put("+", Sym).Nudge(1.4).Put("0.69", Text).Skip(2.8).Put("in this case", Text);
        var map = new PdfStyleMap(g, 1);

        using var dir = new TempDir();
        var lines = Enumerable.Range(0, 4)
            .Select(_ => new W.Paragraph(R("Body text that fills the column from the left margin to the right one"))).ToList();
        lines.Add(new W.Paragraph(R("so the input is vIN = 0.5µA×10kΩ+0.69 in this case")));
        var path = WriteDocx(dir, "inline-spacing.docx", lines.ToArray());

        DocxStyleRestorer.Restore(path, map, CancellationToken.None);

        var last = ReadBody(path).Elements(Wn + "p").Last(p => p.Descendants(Wn + "t").Any());
        Assert.Equal("so the input is vIN = 0.5 µA × 10 kΩ + 0.69 in this case", Texts(last));
    }

    /// <summary>
    /// A square root inside a line of text: Word writes its sign as a stray letter ("p2.5/0.256") and draws the
    /// overline as a separate line. The restorer writes the root as inline Office Math.
    /// </summary>
    [Fact]
    public void Restorer_writes_a_root_in_running_text_as_inline_math()
    {
        var g = new List<PdfStyledGlyph>();
        for (var row = 0; row < 4; row++)
            new Line(g, 72, 720 - 12 * row).Put("Body text that fills the column from the left margin to the right one", Text);
        var line = new Line(g, 72, 660).Put("so the input is x", Text).Skip(2.8).Put("=", Sym).Skip(2.8).Put("√", Sym);
        var barLeft = line.X;
        line.Put("2.5/0.256", Text);
        var barRight = line.X;
        line.Skip(2.8).Put("=", Sym).Skip(2.8).Put("3.12 V, which is larger than the output here", Text);
        var map = new PdfStyleMap(g, 1, [new PdfHorizontalRule(1, barLeft, barRight, 668.2)]);

        using var dir = new TempDir();
        var lines = Enumerable.Range(0, 4)
            .Select(_ => new W.Paragraph(R("Body text that fills the column from the left margin to the right one"))).ToList();
        lines.Add(new W.Paragraph(R("so the input is x = "), R("p"), R("2.5/0.256 = 3.12 V, which is larger than the output here")));
        var path = WriteDocx(dir, "inline-root.docx", lines.ToArray());

        DocxStyleRestorer.Restore(path, map, CancellationToken.None);

        var last = ReadBody(path).Elements(Wn + "p").Last(p => p.Descendants(Wn + "t").Any());
        var math = Assert.Single(last.Elements(M + "oMath"));
        var rad = Assert.Single(math.Descendants(M + "rad"));
        Assert.Equal("2.5/0.256", string.Concat(rad.Element(M + "e")!.Descendants(M + "t").Select(t => t.Value)));
        var before = string.Concat(math.ElementsBeforeSelf().SelectMany(e => e.Descendants(Wn + "t")).Select(t => t.Value));
        var after = string.Concat(math.ElementsAfterSelf().SelectMany(e => e.Descendants(Wn + "t")).Select(t => t.Value));
        Assert.Equal("so the input is x = ", before);
        Assert.Equal(" = 3.12 V, which is larger than the output here", after);

        using var doc = WordprocessingDocument.Open(path, false);
        var errors = new OpenXmlValidator().Validate(doc).Select(e => e.Description).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    /// <summary>
    /// The first piece of an equation starts a page (the PDF page starts with the equation): the break moves to
    /// the equation and the text after it does not get a second one.
    /// </summary>
    [Fact]
    public void Restorer_moves_a_page_break_to_the_equation_only_once()
    {
        using var dir = new TempDir();
        var path = WriteWordLikeDocx(dir);
        using (var doc = WordprocessingDocument.Open(path, true))
        {
            var numerator = doc.MainDocumentPart!.Document.Body!.Elements<W.Paragraph>().ElementAt(4);
            numerator.PrependChild(new W.ParagraphProperties(new W.PageBreakBefore()));
            doc.MainDocumentPart.Document.Save();
        }

        DocxStyleRestorer.Restore(path, Map(), CancellationToken.None);

        var body = ReadBody(path);
        var breaks = body.Descendants(Wn + "pageBreakBefore").ToList();
        var only = Assert.Single(breaks);
        Assert.NotNull(only.Parent!.Parent!.Element(M + "oMath") ?? only.Parent!.Parent!.Element(M + "oMathPara"));
    }

    /// <summary>
    /// A fraction inside a line of text: Word puts the numerator on a line of its own above, skips the room with a
    /// tab and appends the denominator at the end of the line. The restorer writes the fraction as inline math
    /// right after the glyph in front of it.
    /// </summary>
    [Fact]
    public void Restorer_writes_a_fraction_in_running_text_as_inline_math()
    {
        var g = new List<PdfStyledGlyph>();
        for (var row = 0; row < 4; row++)
            new Line(g, 72, 720 - 12 * row).Put("Body text that fills the column from the left margin to the right one", Text);
        var line = new Line(g, 90, 660).Put("so the output is v", Text).Skip(2.8).Put("=", Sym).Skip(2.8).Put("V", Var).Skip(2)
            .Put("−", Sym).Skip(2).Put("β", Var);
        var barLeft = line.X + 1;
        new Line(g, barLeft, 666.8).Put("R", Var).Put("C", Sub, -1.5, -1);
        new Line(g, barLeft, 653.2).Put("R", Var).Put("B", Sub, -1.5, -1);
        var barRight = barLeft + 10;
        line.At(barRight + 1.5).Put("(v", Text).Put(")", Text).Skip(2.5).Put("so the gain is about that much here.", Text);
        var map = new PdfStyleMap(g, 1, [new PdfHorizontalRule(1, barLeft, barRight, 662.5)]);

        using var dir = new TempDir();
        var lines = Enumerable.Range(0, 4)
            .Select(_ => new W.Paragraph(R("Body text that fills the column from the left margin to the right one"))).ToList();
        lines.Add(new W.Paragraph(R("R"), R("C", true)));
        lines.Add(new W.Paragraph(R("so the output is v = V − β"), Tab(), R("(v) so the gain is about that much here. "), R("R"), R("B", true)));
        var path = WriteDocx(dir, "inline-fraction.docx", lines.ToArray());

        DocxStyleRestorer.Restore(path, map, CancellationToken.None);

        var body = ReadBody(path);
        var paragraphs = body.Elements(Wn + "p").Where(p => p.Descendants(Wn + "t").Any() || p.Descendants(M + "oMath").Any()).ToList();
        Assert.Equal(5, paragraphs.Count); // the numerator line is gone
        var last = paragraphs[^1];
        var math = Assert.Single(last.Elements(M + "oMath"));
        var frac = Assert.Single(math.Descendants(M + "f"));
        Assert.Equal("RC", string.Concat(frac.Element(M + "num")!.Descendants(M + "t").Select(t => t.Value)));
        Assert.Equal("RB", string.Concat(frac.Element(M + "den")!.Descendants(M + "t").Select(t => t.Value)));
        Assert.Equal("so the output is v = V − β", string.Concat(math.ElementsBeforeSelf().SelectMany(e => e.Descendants(Wn + "t")).Select(t => t.Value)));
        Assert.Equal("(v) so the gain is about that much here.", string.Concat(math.ElementsAfterSelf().SelectMany(e => e.Descendants(Wn + "t")).Select(t => t.Value)));
        Assert.Empty(last.Descendants(Wn + "tab"));
    }

    /// <summary>Converting a document that already holds the equations keeps every one of them.</summary>
    [Fact]
    public void Restorer_run_twice_keeps_the_equations()
    {
        using var dir = new TempDir();
        var path = WriteWordLikeDocx(dir);
        DocxStyleRestorer.Restore(path, Map(), CancellationToken.None);
        var once = ReadBody(path).ToString(SaveOptions.DisableFormatting);

        DocxStyleRestorer.Restore(path, Map(), CancellationToken.None);

        var body = ReadBody(path);
        var math = Assert.Single(body.Descendants(M + "oMath"));
        Assert.Single(math.Descendants(M + "f"));
        Assert.Equal(
            string.Concat(XElement.Parse(once).Descendants().Where(e => e.Name == M + "t" || e.Name == Wn + "t").Select(e => e.Value)),
            string.Concat(body.Descendants().Where(e => e.Name == M + "t" || e.Name == Wn + "t").Select(e => e.Value)));
    }
}
