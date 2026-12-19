// Fidelity regression gate: converts every file of the corpus in tests/fidelity/baseline.json with the built-in
// engine, measures it and fails when a metric is worse than the recorded baseline. Used by CI on every push / PR.
//
//   pdf-docx  PDF -> DOCX, measured with Program.Measure (alignment, family, size, bold, italic, diacritics, gaps).
//   docx-txt  DOCX -> TXT, compared with a reviewed expected text file (exact match after line-ending normalisation).
//   expectError: true  the conversion must fail with a clear error (scanned, encrypted, corrupt input).

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ZapDocs.Converters.BuiltIn;
using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Fidelity;

internal static class Gate
{
    internal const string PdfDocx = "pdf-docx";
    internal const string DocxTxt = "docx-txt";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static async Task<int> RunAsync(string[] args)
    {
        string? baselineArg = null;
        string? outArg = null;
        var update = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--baseline" when i + 1 < args.Length:
                    baselineArg = args[++i];
                    break;
                case "--out" when i + 1 < args.Length:
                    outArg = args[++i];
                    break;
                case "--update":
                    update = true;
                    break;
                default:
                    Console.Error.WriteLine("ERROR: unknown gate option '" + args[i] + "'");
                    Console.Error.WriteLine("Usage: ZapDocs.Fidelity gate [--baseline <file>] [--out <folder>] [--update]");
                    return 1;
            }
        }

        var root = FindRepoRoot();
        if (root is null)
        {
            Console.Error.WriteLine("ERROR: run the gate inside the ZapDocs repository (ZapDocs.sln not found).");
            return 1;
        }

        var baselinePath = Path.GetFullPath(baselineArg ?? Path.Combine(root, "tests", "fidelity", "baseline.json"));
        var outDir = Path.GetFullPath(outArg ?? Path.Combine(root, "TestResults", "fidelity"));
        Directory.CreateDirectory(outDir);

        Baseline baseline;
        try
        {
            baseline = JsonSerializer.Deserialize<Baseline>(File.ReadAllText(baselinePath), Json)
                ?? throw new InvalidDataException("empty file");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: could not read the baseline {baselinePath}: {ex.Message}");
            return 1;
        }

        var results = new List<CaseResult>();
        foreach (var c in baseline.Cases)
        {
            results.Add(await RunCaseAsync(root, outDir, baseline, c, update));
        }

        // Files dropped into a corpus folder but not yet in the baseline.
        var known = new HashSet<string>(baseline.Cases.Select(c => Normalize(c.File)), StringComparer.OrdinalIgnoreCase);
        foreach (var folder in baseline.CorpusFolders)
        {
            var dir = Path.Combine(root, folder);
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(dir).Order(StringComparer.Ordinal))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext is not (".pdf" or ".docx"))
                {
                    continue;
                }

                var rel = Normalize(Path.GetRelativePath(root, file));
                if (known.Contains(rel))
                {
                    continue;
                }

                var c = new GateCase
                {
                    File = rel,
                    Kind = ext == ".pdf" ? PdfDocx : DocxTxt,
                    Expected = ext == ".docx" ? Normalize(Path.Combine("tests", "fidelity", "expected", Path.GetFileName(file) + ".txt")) : null,
                };
                if (update)
                {
                    baseline.Cases.Add(c);
                    results.Add(await RunCaseAsync(root, outDir, baseline, c, update: true));
                }
                else
                {
                    results.Add(new CaseResult(c, Status.Fail,
                        ["new corpus file without a baseline: run `ZapDocs.Fidelity gate --update` and commit the result"]));
                }
            }
        }

        if (update)
        {
            File.WriteAllText(baselinePath, JsonSerializer.Serialize(baseline, Json) + Environment.NewLine, new UTF8Encoding(false));
            Console.WriteLine("Baseline updated: " + baselinePath);
        }

        var summary = BuildSummary(results, update);
        File.WriteAllText(Path.Combine(outDir, "gate-summary.md"), summary, new UTF8Encoding(false));
        var stepSummary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (!string.IsNullOrEmpty(stepSummary))
        {
            File.AppendAllText(stepSummary, summary, new UTF8Encoding(false));
        }

        var failed = results.Count(r => r.Status == Status.Fail);
        Console.WriteLine();
        Console.WriteLine(failed == 0
            ? $"Fidelity gate passed: {results.Count} case(s). Reports: {outDir}"
            : $"Fidelity gate FAILED: {failed} of {results.Count} case(s) regressed. Reports: {outDir}");
        return failed == 0 ? 0 : 1;
    }

    private static async Task<CaseResult> RunCaseAsync(string root, string outDir, Baseline baseline, GateCase c, bool update)
    {
        var input = Path.Combine(root, c.File);
        var caseDir = Path.Combine(outDir, Path.GetFileName(c.File));
        Directory.CreateDirectory(caseDir);
        Console.WriteLine();
        Console.WriteLine($"==== {c.File} ({c.Kind}{(c.ExpectError ? ", expects an error" : string.Empty)})");

        if (!File.Exists(input))
        {
            return Report(new CaseResult(c, Status.Fail, ["input file not found"]));
        }

        try
        {
            switch (c.Kind)
            {
                case PdfDocx:
                    return Report(await RunPdfDocxAsync(input, caseDir, baseline, c, update));
                case DocxTxt:
                    return Report(await RunDocxTxtAsync(root, input, caseDir, c, update));
                default:
                    return Report(new CaseResult(c, Status.Fail, [$"unknown kind '{c.Kind}' (use {PdfDocx} or {DocxTxt})"]));
            }
        }
        catch (Exception ex) when (c.ExpectError)
        {
            Console.WriteLine("  expected error: " + ex.Message);
            return Report(new CaseResult(c, Status.Pass, ["failed as expected: " + ex.Message]));
        }
        catch (Exception ex)
        {
            return Report(new CaseResult(c, Status.Fail, ["conversion error: " + ex.Message]));
        }
    }

    private static async Task<CaseResult> RunPdfDocxAsync(string input, string caseDir, Baseline baseline, GateCase c, bool update)
    {
        var name = Path.GetFileNameWithoutExtension(input);
        var docx = Path.Combine(caseDir, name + ".builtin.docx");
        await new PdfToDocxConverter().ConvertAsync(input, docx, null, CancellationToken.None);
        if (c.ExpectError)
        {
            return new CaseResult(c, Status.Fail, ["the conversion should have failed but produced a DOCX"]);
        }

        var map = PdfStyleExtractor.Extract(input, CancellationToken.None);
        var m = Program.Measure(docx, map);
        File.WriteAllText(Path.Combine(caseDir, "fidelity-builtin.md"),
            Program.BuildReport("ZapDocs built-in", input, docx, m), new UTF8Encoding(false));

        var current = new Metrics
        {
            Aligned = Pct(m.Matched, m.DocxChars),
            Family = Pct(m.FamilyOk, m.Matched),
            Size = Pct(m.SizeOk, m.SizeCompared),
            Bold = Pct(m.BoldOk, m.Matched),
            Italic = Pct(m.ItalicOk, m.Matched),
            StrayDiacritics = m.StrayCount,
            GapsMissing = m.GapMissing,
        };
        File.WriteAllText(Path.Combine(caseDir, "metrics.json"), JsonSerializer.Serialize(current, Json), new UTF8Encoding(false));
        Console.WriteLine("  " + current.Describe());

        if (update || c.Metrics is null)
        {
            var wasMissing = c.Metrics is null;
            c.Metrics = current;
            return wasMissing && !update
                ? new CaseResult(c, Status.Fail, ["no baseline metrics: run `ZapDocs.Fidelity gate --update`"])
                : new CaseResult(c, Status.Updated, ["baseline set: " + current.Describe()]);
        }

        var tol = baseline.TolerancePercent;
        var problems = new List<string>();
        var notes = new List<string>();
        ComparePct("aligned", c.Metrics.Aligned, current.Aligned, tol, problems, notes);
        ComparePct("family", c.Metrics.Family, current.Family, tol, problems, notes);
        ComparePct("size", c.Metrics.Size, current.Size, tol, problems, notes);
        ComparePct("bold", c.Metrics.Bold, current.Bold, tol, problems, notes);
        ComparePct("italic", c.Metrics.Italic, current.Italic, tol, problems, notes);
        CompareCount("stray diacritics", c.Metrics.StrayDiacritics, current.StrayDiacritics, problems, notes);
        CompareCount("word gaps missing", c.Metrics.GapsMissing, current.GapsMissing, problems, notes);

        return problems.Count > 0
            ? new CaseResult(c, Status.Fail, problems)
            : new CaseResult(c, Status.Pass, notes.Count > 0 ? notes : [current.Describe()]);
    }

    private static async Task<CaseResult> RunDocxTxtAsync(string root, string input, string caseDir, GateCase c, bool update)
    {
        var txt = Path.Combine(caseDir, Path.GetFileNameWithoutExtension(input) + ".txt");
        await new DocxToTxtConverter().ConvertAsync(input, txt, null, CancellationToken.None);
        if (c.ExpectError)
        {
            return new CaseResult(c, Status.Fail, ["the conversion should have failed but produced a TXT"]);
        }

        var actual = NormalizeText(File.ReadAllText(txt, Encoding.UTF8));
        if (c.Expected is null)
        {
            return new CaseResult(c, Status.Fail, ["no `expected` text file given in the baseline"]);
        }

        var expectedPath = Path.Combine(root, c.Expected);
        if (update || !File.Exists(expectedPath))
        {
            if (!update)
            {
                return new CaseResult(c, Status.Fail, [$"expected text {c.Expected} is missing: run `ZapDocs.Fidelity gate --update`"]);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(expectedPath)!);
            File.WriteAllText(expectedPath, actual, new UTF8Encoding(false));
            return new CaseResult(c, Status.Updated, [$"expected text written ({actual.Length} chars): review it before committing"]);
        }

        var expected = NormalizeText(File.ReadAllText(expectedPath, Encoding.UTF8));
        if (expected == actual)
        {
            return new CaseResult(c, Status.Pass, [$"text matches {c.Expected} ({actual.Length} chars)"]);
        }

        return new CaseResult(c, Status.Fail, [FirstDifference(expected, actual)]);
    }

    private static void ComparePct(string label, double? expected, double? actual, double tol, List<string> problems, List<string> notes)
    {
        if (expected is null || actual is null)
        {
            if (expected != actual)
            {
                notes.Add($"{label}: {Fmt(expected)} → {Fmt(actual)} (not comparable)");
            }

            return;
        }

        if (actual < expected - tol)
        {
            problems.Add($"{label} dropped: {Fmt(expected)} → {Fmt(actual)} (tolerance {tol.ToString("0.##", Inv)} pts)");
        }
        else if (actual > expected + tol)
        {
            notes.Add($"{label} improved: {Fmt(expected)} → {Fmt(actual)} (run `gate --update` to raise the bar)");
        }
    }

    private static void CompareCount(string label, int expected, int actual, List<string> problems, List<string> notes)
    {
        if (actual > expected)
        {
            problems.Add($"{label} increased: {expected} → {actual}");
        }
        else if (actual < expected)
        {
            notes.Add($"{label} improved: {expected} → {actual} (run `gate --update` to raise the bar)");
        }
    }

    private static string FirstDifference(string expected, string actual)
    {
        var e = expected.Split('\n');
        var a = actual.Split('\n');
        for (var i = 0; i < Math.Max(e.Length, a.Length); i++)
        {
            var el = i < e.Length ? e[i] : "<end of file>";
            var al = i < a.Length ? a[i] : "<end of file>";
            if (el != al)
            {
                return $"text differs at line {i + 1}: expected `{Truncate(el)}`, got `{Truncate(al)}`";
            }
        }

        return "text differs";
    }

    private static CaseResult Report(CaseResult r)
    {
        var tag = r.Status switch { Status.Pass => "PASS", Status.Updated => "UPDATED", _ => "FAIL" };
        foreach (var line in r.Messages)
        {
            Console.WriteLine($"  [{tag}] {line}");
        }

        return r;
    }

    private static string BuildSummary(List<CaseResult> results, bool update)
    {
        var sb = new StringBuilder();
        sb.AppendLine(update ? "## Fidelity baseline update" : "## Fidelity regression gate");
        sb.AppendLine();
        sb.AppendLine("| Result | File | Kind | Details |");
        sb.AppendLine("| --- | --- | --- | --- |");
        foreach (var r in results)
        {
            var icon = r.Status switch { Status.Pass => "✅", Status.Updated => "📝", _ => "❌" };
            var details = string.Join("<br>", r.Messages.Select(m => m.Replace("|", "\\|")));
            sb.AppendLine($"| {icon} | `{r.Case.File}` | {r.Case.Kind}{(r.Case.ExpectError ? " (error expected)" : string.Empty)} | {details} |");
        }

        sb.AppendLine();
        return sb.ToString();
    }

    private static double? Pct(int ok, int total) =>
        total == 0 ? null : Math.Round(100.0 * ok / total, 2, MidpointRounding.AwayFromZero);

    private static string Fmt(double? value) =>
        value is null ? "n/a" : value.Value.ToString("0.##", Inv) + " %";

    private static string Truncate(string value) =>
        value.Length <= 80 ? value : value[..80] + "...";

    private static string NormalizeText(string text) =>
        text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');

    private static string Normalize(string path) => path.Replace('\\', '/');

    private static string? FindRepoRoot()
    {
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "ZapDocs.sln")))
                {
                    return dir.FullName;
                }

                dir = dir.Parent;
            }
        }

        return null;
    }

    private enum Status
    {
        Pass,
        Fail,
        Updated,
    }

    private sealed record CaseResult(GateCase Case, Status Status, List<string> Messages);

    internal sealed class Baseline
    {
        /// <summary>How many percentage points a percent metric may drop before the gate fails.</summary>
        public double TolerancePercent { get; set; } = 0.5;

        /// <summary>Folders whose PDF/DOCX files must all have a case (new files fail until the baseline is updated).</summary>
        public List<string> CorpusFolders { get; set; } = new();

        public List<GateCase> Cases { get; set; } = new();
    }

    internal sealed class GateCase
    {
        public string File { get; set; } = string.Empty;

        public string Kind { get; set; } = PdfDocx;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool ExpectError { get; set; }

        public string? Note { get; set; }

        /// <summary>docx-txt: the reviewed expected text, relative to the repository root.</summary>
        public string? Expected { get; set; }

        /// <summary>pdf-docx: the recorded metrics.</summary>
        public Metrics? Metrics { get; set; }
    }

    internal sealed class Metrics
    {
        public double? Aligned { get; set; }

        public double? Family { get; set; }

        public double? Size { get; set; }

        public double? Bold { get; set; }

        public double? Italic { get; set; }

        public int StrayDiacritics { get; set; }

        public int GapsMissing { get; set; }

        public string Describe() =>
            $"aligned {Fmt(Aligned)}, family {Fmt(Family)}, size {Fmt(Size)}, bold {Fmt(Bold)}, italic {Fmt(Italic)}, " +
            $"stray diacritics {StrayDiacritics}, word gaps missing {GapsMissing}";
    }
}
