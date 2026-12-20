using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using ZapDocs.Core;

namespace ZapDocs.Converters.PdfStyle;

/// <summary>Target character formatting of one DOCX character (value equality: equal targets share a run).</summary>
/// <param name="VertAlign">1 superscript, -1 subscript, 0 baseline (taken from the PDF glyph position).</param>
internal sealed record DocxTarget(string Family, int HalfPoints, bool Bold, bool Italic, int VertAlign = 0);

/// <summary>Per-paragraph result of the alignment: target style and gap flag for every visible character.</summary>
internal sealed class ParaPlan
{
    public string Text { get; init; } = string.Empty;

    public DocxTarget?[] Targets { get; init; } = [];

    /// <summary>A word space must follow this character.</summary>
    public bool[] SpaceAfter { get; init; } = [];

    public bool HasChanges => Targets.Any(t => t != null) || SpaceAfter.Any(s => s);
}

public static partial class DocxStyleRestorer
{
    /// <summary>Below this match ratio the restorer cannot follow the document and only fixes diacritics.</summary>
    private const double MinMatchRatio = 0.6;

    private sealed class PartData
    {
        public PartData(string name, XDocument doc)
        {
            Name = name;
            Doc = doc;
            Root = doc.Root!;
        }

        public string Name { get; }

        public XDocument Doc { get; }

        public XElement Root { get; }

        public List<DocPara> Paragraphs { get; set; } = [];

        public int[] Match { get; set; } = [];

        public int CharCount => Paragraphs.Sum(p => p.Chars.Count);
    }

    private sealed class RestoreState
    {
        public int RunsChanged;
        public int Spaces;
        public readonly Dictionary<XElement, ParaPlan> Plans = new();
        public readonly Dictionary<string, Dictionary<DocxTarget, int>> StyleStats = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Restores family, size, bold and italic of every run of a DOCX that Word produced from a PDF, fixes split
    /// diacritics and inserts the word gaps Word lost. The file is modified in place (rewritten as a whole, all
    /// untouched parts are copied unchanged); on any exception the original file is left as it was.
    /// When fewer than 60 % of the DOCX characters can be matched to PDF glyphs, only diacritics are fixed.
    /// </summary>
    /// <param name="docxPath">The DOCX to modify.</param>
    /// <param name="map">The glyph styles extracted from the source PDF.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>What was changed.</returns>
    public static DocxRestoreReport Restore(string docxPath, PdfStyleMap map, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(docxPath);
        ArgumentNullException.ThrowIfNull(map);
        cancellationToken.ThrowIfCancellationRequested();

        // 1. Load the text parts and the style sheet.
        var parts = new List<PartData>();
        XDocument? styles;
        using (var fs = new FileStream(docxPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
        {
            foreach (var name in zip.Entries.Select(e => e.FullName).Where(n => Wx.TextPartName.IsMatch(n)).ToList())
            {
                var doc = Wx.TryLoad(zip, name);
                if (doc?.Root != null)
                    parts.Add(new PartData(name, doc));
            }
            styles = Wx.TryLoad(zip, "word/styles.xml");
        }
        parts = parts
            .OrderBy(p => p.Name.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(p => p.Name, StringComparer.Ordinal)
            .ToList();

        var dirty = new HashSet<string>(StringComparer.Ordinal);

        // 2. Diacritics (always).
        var diacritics = 0;
        foreach (var part in parts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var n = FixDiacritics(part.Root);
            if (n > 0)
            {
                diacritics += n;
                dirty.Add(part.Name);
            }
            part.Paragraphs = DocxText.Collect(part.Root);
        }

        var total = parts.Sum(p => p.CharCount);
        var glyphs = map.Glyphs;
        var matched = 0;
        if (total > 0 && glyphs.Count > 0)
        {
            var aligner = new PartAligner(glyphs, cancellationToken);
            foreach (var part in parts)
            {
                part.Match = aligner.Align(part);
                matched += part.Match.Count(m => m >= 0);
            }
        }

        var report = new DocxRestoreReport(total, matched, 0, diacritics, 0);
        var state = new RestoreState();
        var stylesDirty = false;

        if (total > 0 && report.MatchRatio >= MinMatchRatio)
        {
            // 3. Per-paragraph plans and edits.
            var body = map.BodyStyle;
            var bodyFamily = string.IsNullOrWhiteSpace(body.Family) ? "Times New Roman" : body.Family;
            var bodyHp = body.HalfPoints is >= 2 and <= 3276 ? body.HalfPoints : 22;

            foreach (var part in parts)
            {
                if (part.Match.Length == 0)
                    continue;
                if (ApplyPart(part, glyphs, bodyHp, state, cancellationToken))
                    dirty.Add(part.Name);
                if (MirrorFallbacks(part, state))
                    dirty.Add(part.Name);
            }

            foreach (var part in parts)
            {
                if (part.Match.Length == 0)
                    continue;
                var columns = WidenTableColumns(part, glyphs);
                if (columns > 0)
                {
                    dirty.Add(part.Name);
                    Log.Info($"Style restore: widened {columns} table column(s) in {part.Name}.");
                }
            }

            foreach (var part in parts)
            {
                var breaks = RestorePageBreaks(part, glyphs, map.PageHeights);
                if (breaks > 0)
                {
                    dirty.Add(part.Name);
                    Log.Info($"Style restore: {breaks} PDF page break(s) restored in {part.Name}.");
                }
            }

            // Glyph of every character, for the figure fixes that run after the equations changed the text.
            var lookups = parts.Where(p => p.Match.Length > 0).ToDictionary(p => p, p => new GlyphLookup(p));

            // Display equations: Office Math in place of Word's broken pieces (after all edits that use the alignment).
            RestoreEquations(parts, map, dirty, cancellationToken);

            // Figure labels Word took apart (they move characters, so they come last).
            foreach (var (part, lookup) in lookups)
            {
                var labels = RestoreFigureLabels(part, lookup, glyphs);
                if (labels > 0)
                {
                    dirty.Add(part.Name);
                    Log.Info($"Style restore: {labels} figure label(s) put back together in {part.Name}.");
                }
            }

            if (styles?.Root != null && UpdateStyles(styles.Root, bodyFamily, bodyHp, state.StyleStats))
                stylesDirty = true;

            report = new DocxRestoreReport(total, matched, state.RunsChanged, diacritics, state.Spaces);
        }
        else if (total > 0)
        {
            Log.Warn(string.Create(CultureInfo.InvariantCulture,
                $"Style restore: only {matched} of {total} characters matched the PDF ({report.MatchRatio:P0}); changing diacritics only."));
        }

        // Thin rules (e.g. the line under a running header) must not push text away.
        foreach (var part in parts)
        {
            var rules = UnwrapThinRules(part.Root);
            if (rules > 0)
            {
                dirty.Add(part.Name);
                Log.Info($"Style restore: {rules} thin rule(s) in {part.Name} no longer wrap text.");
            }
        }

        // 4. Write.
        cancellationToken.ThrowIfCancellationRequested();
        var replaced = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            if (dirty.Contains(part.Name))
                replaced[part.Name] = Wx.Serialize(part.Doc);
        }
        if (stylesDirty && styles != null)
            replaced["word/styles.xml"] = Wx.Serialize(styles);
        if (replaced.Count > 0)
            Wx.RewritePackage(docxPath, replaced);

        return report;
    }

    /// <summary>Merges base letter + spacing accent pairs inside w:t elements (outside Office Math). Returns the number of merges.</summary>
    private static int FixDiacritics(XElement root)
    {
        var fixedCount = 0;
        foreach (var t in root.Descendants(Wx.T).ToList())
        {
            var s = t.Value;
            if (s.Length < 2 || Wx.InMath(t))
                continue;
            var c = DiacriticComposer.ComposeText(s);
            if (!string.Equals(c, s, StringComparison.Ordinal))
            {
                fixedCount += Math.Max(0, s.Length - c.Length);
                t.Value = c;
            }
        }
        return fixedCount;
    }

    /// <summary>Builds and applies the plan of every paragraph of a part. Returns true when something changed.</summary>
    private static bool ApplyPart(PartData part, IReadOnlyList<PdfStyledGlyph> glyphs, int bodyHp, RestoreState state, CancellationToken ct)
    {
        var changedAny = false;
        var offset = 0;
        var counter = 0;
        foreach (var para in part.Paragraphs)
        {
            if ((++counter & 63) == 0)
                ct.ThrowIfCancellationRequested();

            var count = para.Chars.Count;
            if (count == 0)
                continue;
            var plan = BuildPlan(para, part.Match, offset, glyphs, bodyHp);
            offset += count;
            if (!plan.HasChanges)
                continue;

            state.Plans[para.P] = plan;
            state.Spaces += plan.SpaceAfter.Count(s => s);
            var styleId = para.StyleId;
            if (styleId != null && !Wx.InTextBox(para.P))
                CountStyle(state, styleId, plan);

            state.RunsChanged += ApplyPlan(para, plan);
            DropCalibriFit(para.P);
            changedAny = true;
        }
        return changedAny;
    }

    private static void CountStyle(RestoreState state, string styleId, ParaPlan plan)
    {
        if (!state.StyleStats.TryGetValue(styleId, out var counts))
        {
            counts = new Dictionary<DocxTarget, int>();
            state.StyleStats[styleId] = counts;
        }
        foreach (var t in plan.Targets)
        {
            if (t == null)
                continue;
            counts.TryGetValue(t, out var c);
            counts[t] = c + 1;
        }
    }

    /// <summary>
    /// Applies the plans of mc:Choice paragraphs to the matching paragraphs of the mc:Fallback (VML) copy: the same
    /// text boxes in the same order. Returns true when something changed.
    /// </summary>
    private static bool MirrorFallbacks(PartData part, RestoreState state)
    {
        var changed = false;
        foreach (var ac in part.Root.Descendants(Wx.AlternateContent).ToList())
        {
            var choice = ac.Element(Wx.Choice);
            var fallback = ac.Element(Wx.Fallback);
            if (choice == null || fallback == null)
                continue;

            var choiceParas = choice.Descendants(Wx.P).Where(p => state.Plans.ContainsKey(p)).ToList();
            if (choiceParas.Count == 0)
                continue;
            var fbParas = fallback.Descendants(Wx.P).ToList();
            var ptr = 0;
            foreach (var cp in choiceParas)
            {
                var plan = state.Plans[cp];
                var limit = Math.Min(fbParas.Count, ptr + 6);
                for (var k = ptr; k < limit; k++)
                {
                    var fbPara = DocxText.Collect(fbParas[k], allowFallback: true).FirstOrDefault(d => d.P == fbParas[k]);
                    if (fbPara == null || fbPara.Chars.Count != plan.Targets.Length)
                        continue;
                    if (!string.Equals(string.Concat(fbPara.Chars.Select(c => c.Text)), plan.Text, StringComparison.Ordinal))
                        continue;
                    ApplyPlan(fbPara, plan);
                    DropCalibriFit(fbPara.P);
                    changed = true;
                    ptr = k + 1;
                    break;
                }
            }
        }
        return changed;
    }
}
