// ZapDocs.Fidelity: measures how well a PDF to DOCX conversion keeps the PDF's fonts, sizes, bold/italic,
// diacritics and word gaps. It is a measurement tool: poor fidelity is reported, not treated as a failure.

using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using ZapDocs.Converters.BuiltIn;
using ZapDocs.Converters.PdfStyle;
using ZapDocs.Converters.Word;

namespace ZapDocs.Fidelity;

internal static class Program
{
    private const string BuiltInId = "builtin";
    private const string WordId = "word";
    private const int PhraseLimit = 25;
    private const int ExampleLimit = 20;
    private const int ContextRadius = 12;

    // Spacing accents that PDF producers draw separately: cedilla, breve, dot above, diaeresis.
    private const string StrayChars = "\u00B8\u02D8\u02D9\u00A8";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace OMath = "http://schemas.openxmlformats.org/officeDocument/2006/math";
    private static readonly XName WBody = W + "body";
    private static readonly XName WParagraph = W + "p";
    private static readonly XName WText = W + "t";
    private static readonly XName WTab = W + "tab";
    private static readonly XName WBreak = W + "br";
    private static readonly XName WCarriageReturn = W + "cr";
    private static readonly XName WTextBox = W + "txbxContent";
    private static readonly XName McFallback = Mc + "Fallback";
    private static readonly XName OMathElement = OMath + "oMath";
    private static readonly XName OMathParagraph = OMath + "oMathPara";

    public static async Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (Exception)
        {
            // Not a console (redirected): keep the default encoding.
        }

        if (args.Length > 0 && args[0] == "gate")
        {
            return await Gate.RunAsync(args[1..]);
        }

        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (UsageException ex)
        {
            Console.Error.WriteLine("ERROR: " + ex.Message);
            PrintUsage(Console.Error);
            return 1;
        }

        if (options.ShowHelp)
        {
            PrintUsage(Console.Out);
            return 0;
        }

        var pdfPath = Path.GetFullPath(options.Input!);
        if (!File.Exists(pdfPath))
        {
            Console.Error.WriteLine("ERROR: input file not found: " + pdfPath);
            return 1;
        }

        var wordInstalled = WordDetector.IsInstalled();
        if (options.Engine == WordId && !wordInstalled)
        {
            Console.Error.WriteLine("ERROR: --engine word needs Microsoft Word, which is not installed.");
            return 1;
        }

        var runWord = wordInstalled && (options.Engine is null or "both" or WordId);
        var runBuiltIn = options.Engine is null or "both" or BuiltInId;
        if (!wordInstalled && options.Engine is null)
        {
            Console.WriteLine("Microsoft Word not found: measuring the built-in engine only.");
        }

        var outDir = Path.GetFullPath(options.OutDir
            ?? Path.Combine(Path.GetDirectoryName(pdfPath)!, "ZapDocs-fidelity"));
        Directory.CreateDirectory(outDir);

        PdfStyleMap map;
        try
        {
            map = PdfStyleExtractor.Extract(pdfPath, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR: could not read the PDF fonts: " + ex.Message);
            return 1;
        }

        var name = Path.GetFileNameWithoutExtension(pdfPath);
        Console.WriteLine("PDF:    " + pdfPath);
        Console.WriteLine($"Pages:  {map.PageCount}, glyphs: {map.Glyphs.Count}");
        Console.WriteLine("Output: " + outDir);

        var failures = 0;
        if (runBuiltIn)
        {
            var builtIn = new PdfToDocxConverter();
            var ok = await RunEngineAsync(BuiltInId, "ZapDocs built-in", name, pdfPath, outDir, map,
                (input, output) => builtIn.ConvertAsync(input, output, null, CancellationToken.None));
            if (!ok)
            {
                failures++;
            }
        }

        if (runWord)
        {
            var ok = await RunEngineAsync(WordId, "Microsoft Word", name, pdfPath, outDir, map, ConvertWithWordAsync);
            if (!ok)
            {
                failures++;
            }
        }

        Console.WriteLine();
        Console.WriteLine(failures == 0
            ? "Done. Reports and DOCX files are in: " + outDir
            : $"Finished with {failures} engine error(s). See the messages above. Output folder: " + outDir);
        return failures == 0 ? 0 : 1;
    }

    private static async Task ConvertWithWordAsync(string input, string output)
    {
        var converter = new WordPdfToDocxConverter();
        await converter.BeginBatchAsync(CancellationToken.None);
        try
        {
            await converter.ConvertAsync(input, output, null, CancellationToken.None);
        }
        finally
        {
            await converter.EndBatchAsync();
        }
    }

    private static async Task<bool> RunEngineAsync(string engine, string label, string name, string pdfPath,
        string outDir, PdfStyleMap map, Func<string, string, Task> convert)
    {
        var docxPath = Path.Combine(outDir, $"{name}.{engine}.docx");
        var reportPath = Path.Combine(outDir, $"fidelity-{engine}.md");
        Console.WriteLine();
        Console.WriteLine($"[{label}] converting...");

        try
        {
            var watch = Stopwatch.StartNew();
            await convert(pdfPath, docxPath);
            var convertSeconds = watch.Elapsed.TotalSeconds;

            var measurement = Measure(docxPath, map);
            measurement.ConvertSeconds = convertSeconds;

            File.WriteAllText(reportPath, BuildReport(label, pdfPath, docxPath, measurement), new UTF8Encoding(false));
            PrintSummary(label, docxPath, reportPath, measurement);
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {label}: {ex.Message}");
            return false;
        }
    }

    private static void PrintSummary(string label, string docxPath, string reportPath, Measurement m)
    {
        Console.WriteLine(
            $"  {m.DocxChars} DOCX characters, aligned {Pct(m.Matched, m.DocxChars)}, " +
            $"family {Pct(m.FamilyOk, m.Matched)}, size {Pct(m.SizeOk, m.SizeCompared)}, " +
            $"bold {Pct(m.BoldOk, m.Matched)}, italic {Pct(m.ItalicOk, m.Matched)}");
        Console.WriteLine(
            $"  stray diacritics left: {m.StrayCount}, word gaps missing: {m.GapMissing} of {m.GapChecked} checked" +
            (m.GapNote is null ? string.Empty : " (" + m.GapNote + ")"));
        Console.WriteLine("  DOCX:   " + docxPath);
        Console.WriteLine("  Report: " + reportPath);
    }

    internal static Measurement Measure(string docxPath, PdfStyleMap map)
    {
        var glyphs = map.Glyphs;
        var chars = DocxStyleInspector.Read(docxPath);

        var pdfTexts = new List<string>(glyphs.Count);
        foreach (var g in glyphs)
        {
            pdfTexts.Add(g.Text);
        }

        var docxTexts = new List<string>(chars.Count);
        foreach (var c in chars)
        {
            docxTexts.Add(c.Text);
        }

        var align = GlyphAligner.Align(pdfTexts, docxTexts);
        if (align.Length != chars.Count)
        {
            throw new InvalidOperationException(
                $"the aligner returned {align.Length} entries for {chars.Count} DOCX characters");
        }

        var m = new Measurement { PdfPages = map.PageCount, PdfGlyphs = glyphs.Count, DocxChars = chars.Count };

        // First pass: full DOCX text (no whitespace) with the offset of every character, and the family counts.
        var all = new StringBuilder();
        var offset = new int[chars.Count];
        var pdfFamilies = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var docxFamilies = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var g in glyphs)
        {
            CountKey(pdfFamilies, g.Style.Family);
            if (g.Style.Bold)
            {
                m.PdfBold++;
            }
        }

        for (var d = 0; d < chars.Count; d++)
        {
            var c = chars[d];
            offset[d] = all.Length;
            all.Append(c.Text);
            CountKey(docxFamilies, c.Style.Family);
            if (c.Style.Bold)
            {
                m.DocxBold++;
            }
        }

        var full = all.ToString();

        // Second pass: style agreement of every aligned character, and the stray diacritics.
        var mismatch = new bool[chars.Count];
        for (var d = 0; d < chars.Count; d++)
        {
            var c = chars[d];
            if (c.Text.Length == 1 && StrayChars.IndexOf(c.Text[0]) >= 0)
            {
                m.StrayCount++;
                if (m.StrayExamples.Count < ExampleLimit)
                {
                    m.StrayExamples.Add(Context(full, offset[d], c.Text.Length, 15));
                }
            }

            var p = align[d];
            if (p < 0)
            {
                continue;
            }

            m.Matched++;
            var expected = glyphs[p].Style;
            var actual = c.Style;

            var familyOk = string.Equals(expected.Family, actual.Family, StringComparison.OrdinalIgnoreCase);
            var boldOk = expected.Bold == actual.Bold;
            var italicOk = expected.Italic == actual.Italic;
            if (familyOk)
            {
                m.FamilyOk++;
            }

            if (boldOk)
            {
                m.BoldOk++;
            }

            if (italicOk)
            {
                m.ItalicOk++;
            }

            // Sub- and superscript glyphs are drawn smaller than the line, so their size is not compared.
            var sizeCompared = glyphs[p].Script == 0;
            var sizeOk = !sizeCompared || Math.Abs(expected.HalfPoints - actual.HalfPoints) <= 1;
            if (sizeCompared)
            {
                m.SizeCompared++;
                if (sizeOk)
                {
                    m.SizeOk++;
                }
            }

            mismatch[d] = !(familyOk && boldOk && italicOk && sizeOk);
        }

        // Worst phrases: runs of consecutive mismatching characters.
        for (var d = 0; d < chars.Count; d++)
        {
            if (!mismatch[d])
            {
                continue;
            }

            var start = d;
            while (d + 1 < chars.Count && mismatch[d + 1])
            {
                d++;
            }

            var length = d - start + 1;
            var text = full.Substring(offset[start], offset[d] + chars[d].Text.Length - offset[start]);
            var expectedStyle = glyphs[align[start]].Style;
            m.Phrases.Add(new Phrase(text, length, expectedStyle, chars[start].Style, chars[start].Part,
                glyphs[align[start]].Page));
        }

        foreach (var key in pdfFamilies.Keys.Union(docxFamilies.Keys, StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(k => pdfFamilies.GetValueOrDefault(k) + docxFamilies.GetValueOrDefault(k)))
        {
            m.Families.Add(new FamilyRow(key, pdfFamilies.GetValueOrDefault(key), docxFamilies.GetValueOrDefault(key)));
        }

        CheckWordGaps(docxPath, chars, align, glyphs, offset, full, m);
        return m;
    }

    // A PDF gap between two glyphs on one line must show as a space in the DOCX. The DOCX inspector drops
    // whitespace, so the body text is read again from word/document.xml and must match the inspector's sequence.
    private static void CheckWordGaps(string docxPath, IReadOnlyList<DocxStyledChar> chars, int[] align,
        IReadOnlyList<PdfStyledGlyph> glyphs, int[] offset, string full, Measurement m)
    {
        var documentIndexes = new List<int>();
        for (var d = 0; d < chars.Count; d++)
        {
            if (chars[d].Part == "document" && !chars[d].InTextBox)
            {
                documentIndexes.Add(d);
            }
        }

        var units = ReadBodyUnits(docxPath);
        var sameSequence = units.Count == documentIndexes.Count;
        for (var i = 0; sameSequence && i < units.Count; i++)
        {
            sameSequence = units[i].Text == chars[documentIndexes[i]].Text;
        }

        if (!sameSequence)
        {
            m.GapNote = $"not checked: the XML body has {units.Count} characters, the inspector {documentIndexes.Count}";
            return;
        }

        var unitOf = new int[chars.Count];
        Array.Fill(unitOf, -1);
        for (var i = 0; i < documentIndexes.Count; i++)
        {
            unitOf[documentIndexes[i]] = i;
        }

        var docxOf = new int[glyphs.Count];
        Array.Fill(docxOf, -1);
        for (var d = 0; d < chars.Count; d++)
        {
            if (align[d] >= 0 && docxOf[align[d]] < 0)
            {
                docxOf[align[d]] = d;
            }
        }

        for (var k = 1; k < glyphs.Count; k++)
        {
            var g = glyphs[k];
            if (!g.GapBefore || g.LineStart || glyphs[k - 1].Page != g.Page)
            {
                continue;
            }

            var a = docxOf[k - 1];
            var b = docxOf[k];
            if (a < 0 || b < 0 || unitOf[a] < 0 || unitOf[b] != unitOf[a] + 1)
            {
                continue;
            }

            m.GapChecked++;
            if (units[unitOf[b]].SpaceBefore)
            {
                continue;
            }

            m.GapMissing++;
            if (m.GapExamples.Count < ExampleLimit)
            {
                var start = Math.Max(0, offset[a] - ContextRadius);
                var end = Math.Min(full.Length, offset[b] + chars[b].Text.Length + ContextRadius);
                var before = full.Substring(start, offset[b] - start);
                var after = full.Substring(offset[b], end - offset[b]);
                m.GapExamples.Add($"{before}[PDF gap]{after} (page {g.Page})");
            }
        }
    }

    // Body text units of word/document.xml in reading order, skipping mc:Fallback, math and text boxes,
    // like DocxStyleInspector does. SpaceBefore is true when whitespace, a tab, a break or a paragraph start
    // comes before the unit.
    private static List<(string Text, bool SpaceBefore)> ReadBodyUnits(string docxPath)
    {
        var units = new List<(string Text, bool SpaceBefore)>();
        using var zip = ZipFile.OpenRead(docxPath);
        var entry = zip.GetEntry("word/document.xml")
            ?? throw new InvalidDataException("word/document.xml is missing from the DOCX.");
        using var stream = entry.Open();
        var document = XDocument.Load(stream);
        var body = document.Root?.Element(WBody);
        if (body is null)
        {
            return units;
        }

        var space = true;
        WalkBody(body, units, ref space);
        return units;
    }

    private static void WalkBody(XElement element, List<(string Text, bool SpaceBefore)> units, ref bool space)
    {
        if (element.Name == McFallback || element.Name == OMathElement
            || element.Name == OMathParagraph || element.Name == WTextBox)
        {
            return;
        }

        if (element.Name == WText)
        {
            AppendUnits(element.Value, units, ref space);
            return;
        }

        if (element.Name == WTab || element.Name == WBreak || element.Name == WCarriageReturn)
        {
            space = true;
            return;
        }

        if (element.Name == WParagraph)
        {
            space = true;
        }

        foreach (var child in element.Elements())
        {
            WalkBody(child, units, ref space);
        }

        if (element.Name == WParagraph)
        {
            space = true;
        }
    }

    private static void AppendUnits(string text, List<(string Text, bool SpaceBefore)> units, ref bool space)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                space = true;
                continue;
            }

            var unit = c.ToString();
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                unit = text.Substring(i, 2);
                i++;
            }

            units.Add((unit, space));
            space = false;
        }
    }

    internal static string BuildReport(string label, string pdfPath, string docxPath, Measurement m)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# ZapDocs fidelity: " + Cell(Path.GetFileName(pdfPath)));
        sb.AppendLine();
        sb.AppendLine("- Engine: " + label);
        sb.AppendLine("- Measured: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", Inv));
        sb.AppendLine("- PDF: `" + pdfPath + "`");
        sb.AppendLine("- DOCX: `" + docxPath + "`");
        sb.AppendLine("- Conversion time: " + m.ConvertSeconds.ToString("0.0", Inv) + " s");
        sb.AppendLine($"- PDF pages: {m.PdfPages}, PDF glyphs: {m.PdfGlyphs}");
        sb.AppendLine();

        sb.AppendLine("## Summary");
        sb.AppendLine();
        sb.AppendLine("| Measure | Value |");
        sb.AppendLine("| --- | --- |");
        AppendRow(sb, "DOCX characters (without whitespace)", m.DocxChars.ToString(Inv));
        AppendRow(sb, "Aligned to a PDF glyph", $"{m.Matched} ({Pct(m.Matched, m.DocxChars)})");
        AppendRow(sb, "Unaligned DOCX characters", (m.DocxChars - m.Matched).ToString(Inv));
        AppendRow(sb, "Font family agreement (of aligned)", Pct(m.FamilyOk, m.Matched));
        AppendRow(sb, "Size agreement, within 1 half-point (PDF script 0 only)", Pct(m.SizeOk, m.SizeCompared));
        AppendRow(sb, "Bold agreement (of aligned)", Pct(m.BoldOk, m.Matched));
        AppendRow(sb, "Italic agreement (of aligned)", Pct(m.ItalicOk, m.Matched));
        AppendRow(sb, "Bold characters, PDF / DOCX (all)", $"{m.PdfBold} / {m.DocxBold}");
        AppendRow(sb, "Stray diacritic characters left in DOCX text", m.StrayCount.ToString(Inv));
        AppendRow(sb, "Word gaps missing in DOCX / checked",
            m.GapNote ?? $"{m.GapMissing} / {m.GapChecked}");
        sb.AppendLine();

        sb.AppendLine("## Font families");
        sb.AppendLine();
        sb.AppendLine("| Family | PDF glyphs | DOCX characters |");
        sb.AppendLine("| --- | ---: | ---: |");
        foreach (var row in m.Families)
        {
            sb.AppendLine($"| {Cell(row.Family)} | {row.PdfCount} | {row.DocxCount} |");
        }

        sb.AppendLine();
        sb.AppendLine($"## Worst mismatching phrases (top {PhraseLimit} of {m.Phrases.Count})");
        sb.AppendLine();
        sb.AppendLine("Consecutive DOCX characters whose family, size, bold or italic differ from the PDF glyph. " +
                      "Text is shown without spaces; the expected style is the PDF style of the phrase's first character.");
        sb.AppendLine();
        sb.AppendLine("| # | Text | Chars | Expected (PDF) | Actual (DOCX) | Part | Page |");
        sb.AppendLine("| --- | --- | ---: | --- | --- | --- | ---: |");
        var rank = 0;
        foreach (var p in m.Phrases.OrderByDescending(x => x.Length).Take(PhraseLimit))
        {
            rank++;
            sb.AppendLine($"| {rank} | {Cell(Truncate(p.Text, 80))} | {p.Length} | {Cell(Describe(p.Expected))} | " +
                          $"{Cell(Describe(p.Actual))} | {Cell(p.Part)} | {p.Page} |");
        }

        sb.AppendLine();
        sb.AppendLine("## Missing word gaps (first " + ExampleLimit + ")");
        sb.AppendLine();
        if (m.GapNote is not null)
        {
            sb.AppendLine(m.GapNote);
        }
        else if (m.GapExamples.Count == 0)
        {
            sb.AppendLine("None.");
        }
        else
        {
            foreach (var example in m.GapExamples)
            {
                sb.AppendLine("- " + Cell(example));
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Stray diacritics (first " + ExampleLimit + ")");
        sb.AppendLine();
        if (m.StrayExamples.Count == 0)
        {
            sb.AppendLine("None.");
        }
        else
        {
            foreach (var example in m.StrayExamples)
            {
                sb.AppendLine("- " + Cell(example));
            }
        }

        return sb.ToString();

        static void AppendRow(StringBuilder builder, string measure, string value) =>
            builder.AppendLine($"| {Cell(measure)} | {Cell(value)} |");
    }

    private static string Describe(PdfTextStyle style)
    {
        var size = style.SizePt.ToString("0.0#", Inv);
        var bold = style.Bold ? ", bold" : string.Empty;
        var italic = style.Italic ? ", italic" : string.Empty;
        return $"{style.Family}, {size} pt{bold}{italic}";
    }

    private static string Pct(int ok, int total) =>
        total == 0 ? "n/a" : (100.0 * ok / total).ToString("0.0", CultureInfo.InvariantCulture) + " %";

    private static void CountKey(Dictionary<string, int> counts, string key)
    {
        counts.TryGetValue(key, out var n);
        counts[key] = n + 1;
    }

    private static string Context(string text, int start, int length, int radius)
    {
        var from = Math.Max(0, start - radius);
        var to = Math.Min(text.Length, start + length + radius);
        return text.Substring(from, to - from);
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "...";

    // Keeps one value on one Markdown table cell.
    private static string Cell(string value) =>
        value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: ZapDocs.Fidelity <input.pdf> [--out <folder>] [--engine builtin|word|both]");
        writer.WriteLine("       ZapDocs.Fidelity gate [--baseline <file>] [--out <folder>] [--update]");
        writer.WriteLine();
        writer.WriteLine("Converts the PDF to DOCX with each engine and measures how well the font family, size,");
        writer.WriteLine("bold/italic, diacritics and word gaps match the PDF. Writes <name>.<engine>.docx and");
        writer.WriteLine("fidelity-<engine>.md to the output folder.");
        writer.WriteLine("Default output folder: <PDF folder>\\ZapDocs-fidelity. Default engine: both when Word is installed.");
        writer.WriteLine();
        writer.WriteLine("gate: regression gate over the corpus in tests/fidelity/baseline.json (built-in engine).");
        writer.WriteLine("Fails (exit code 1) when a metric is worse than its baseline. --update rewrites the baseline.");
    }

    private sealed class UsageException : Exception
    {
        public UsageException(string message)
            : base(message)
        {
        }
    }

    private sealed class Options
    {
        public string? Input { get; private set; }

        public string? OutDir { get; private set; }

        public string? Engine { get; private set; }

        public bool ShowHelp { get; private set; }

        public static Options Parse(string[] args)
        {
            var options = new Options();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                switch (arg)
                {
                    case "-h":
                    case "--help":
                    case "/?":
                        options.ShowHelp = true;
                        break;

                    case "--out":
                        options.OutDir = NextValue(args, ref i, arg);
                        break;

                    case "--engine":
                    {
                        var engine = NextValue(args, ref i, arg).ToLowerInvariant();
                        if (engine is not (BuiltInId or WordId or "both"))
                        {
                            throw new UsageException("unknown engine '" + engine + "' (use builtin, word or both)");
                        }

                        options.Engine = engine;
                        break;
                    }

                    default:
                        if (arg.StartsWith('-'))
                        {
                            throw new UsageException("unknown option '" + arg + "'");
                        }

                        if (options.Input is not null)
                        {
                            throw new UsageException("only one input PDF can be given");
                        }

                        options.Input = arg;
                        break;
                }
            }

            if (!options.ShowHelp && options.Input is null)
            {
                throw new UsageException("missing input PDF");
            }

            return options;
        }

        private static string NextValue(string[] args, ref int index, string option)
        {
            if (index + 1 >= args.Length)
            {
                throw new UsageException(option + " needs a value");
            }

            index++;
            return args[index];
        }
    }

    internal sealed record Phrase(string Text, int Length, PdfTextStyle Expected, PdfTextStyle Actual, string Part, int Page);

    internal sealed record FamilyRow(string Family, int PdfCount, int DocxCount);

    internal sealed class Measurement
    {
        public double ConvertSeconds { get; set; }

        public int PdfPages { get; set; }

        public int PdfGlyphs { get; set; }

        public int PdfBold { get; set; }

        public int DocxChars { get; set; }

        public int DocxBold { get; set; }

        public int Matched { get; set; }

        public int FamilyOk { get; set; }

        public int BoldOk { get; set; }

        public int ItalicOk { get; set; }

        public int SizeCompared { get; set; }

        public int SizeOk { get; set; }

        public int StrayCount { get; set; }

        public List<string> StrayExamples { get; } = new();

        public int GapChecked { get; set; }

        public int GapMissing { get; set; }

        public string? GapNote { get; set; }

        public List<string> GapExamples { get; } = new();

        public List<Phrase> Phrases { get; } = new();

        public List<FamilyRow> Families { get; } = new();
    }
}
