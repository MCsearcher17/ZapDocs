using System.Globalization;
using System.Xml.Linq;
using ZapDocs.Core;

namespace ZapDocs.Converters.PdfStyle;

public static partial class DocxStyleRestorer
{
    /// <summary>A display block needs at least this share of its glyphs in Word's text to be replaced.</summary>
    private const double MinBlockCoverage = 0.5;

    /// <summary>A paragraph with at least this share of its matched characters in one block belongs to the block.</summary>
    private const double WholeParagraphShare = 0.6;

    /// <summary>Shorter runs of block characters inside a text paragraph are left alone (stray matches).</summary>
    private const int MinRemovedRun = 3;

    private static readonly XName Drawing = Wx.Ns + "drawing";
    private static readonly XName Pict = Wx.Ns + "pict";
    private static readonly XName ObjectName = Wx.Ns + "object";
    private static readonly XName TabName = Wx.Ns + "tab";
    private static readonly XName PgSz = Wx.Ns + "pgSz";
    private static readonly XName PgMar = Wx.Ns + "pgMar";
    private static readonly XName Blip = Wx.A + "blip";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XName WpExtent = Wp + "extent";
    private static readonly XName WpInline = Wp + "inline";
    private static readonly XName WpAnchor = Wp + "anchor";

    /// <summary>Shapes at most this tall (EMU, 2 pt) are lines.</summary>
    private const long FlatShapeEmu = 25400;

    /// <summary>
    /// Reads the display equations of the PDF and writes them into the document part. A failure leaves the part as it
    /// was before (logged), the other restored styles are kept.
    /// </summary>
    private static void RestoreEquations(List<PartData> parts, PdfStyleMap map, HashSet<string> dirty, CancellationToken ct)
    {
        List<MathBlock> blocks;
        try
        {
            blocks = PdfMathReader.Read(map);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Style restore: equations not read: {ex.GetType().Name}: {ex.Message}");
            return;
        }
        if (blocks.Count == 0)
            return;
        var display = blocks.Where(b => !b.Inline).ToList();
        var inline = blocks.Where(b => b.Inline).ToList();

        foreach (var part in parts)
        {
            var backup = new XElement(part.Root);
            try
            {
                var (written, inlineWritten) = RestoreMath(part, display, inline, map.Glyphs, ct);
                if (written > 0)
                {
                    Log.Info(string.Create(CultureInfo.InvariantCulture,
                        $"Style restore: {written} equation line(s) written as Office Math in {part.Name} ({display.Count} found in the PDF)."));
                }
                if (inlineWritten > 0)
                {
                    Log.Info(string.Create(CultureInfo.InvariantCulture,
                        $"Style restore: {inlineWritten} formula(s) in text lines written as Office Math in {part.Name} ({inline.Count} found in the PDF)."));
                }
                if (written + inlineWritten > 0)
                    dirty.Add(part.Name);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                part.Root.ReplaceAll(backup.Attributes(), backup.Nodes());
                Log.Warn($"Style restore: equations left as Word wrote them: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Word's PDF reflow breaks display equations into numerator/main/denominator lines, tab stops and text boxes,
    /// and loses their sub/superscripts. Every display equation the PDF reader found is written as Office Math
    /// (fractions, scripts, roots, growing brackets, equation number on a right tab) in place of Word's pieces.
    /// Runs after all other edits of the part; returns the number of equations written.
    /// </summary>
    private static (int Display, int Inline) RestoreMath(PartData part, IReadOnlyList<MathBlock> blocks,
        IReadOnlyList<MathBlock> inlineBlocks, IReadOnlyList<PdfStyledGlyph> glyphs, CancellationToken ct)
    {
        if (blocks.Count + inlineBlocks.Count == 0 || part.Match.Length == 0
            || !part.Name.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase))
            return (0, 0);
        var body = part.Root.Element(Body);
        if (body is null)
            return (0, 0);

        // The runs were rebuilt by the style edits: collect again; the visible characters are the same.
        var paras = DocxText.Collect(part.Root);
        var before = string.Concat(part.Paragraphs.SelectMany(p => p.Chars).Select(c => c.Text));
        var after = string.Concat(paras.SelectMany(p => p.Chars).Select(c => c.Text));
        if (!string.Equals(before, after, StringComparison.Ordinal) || after.Length != part.Match.Length)
        {
            Log.Warn("Style restore: the text changed while restyling; equations are left as Word wrote them.");
            return (0, 0);
        }

        var blockOf = new Dictionary<int, int>();
        for (var b = 0; b < blocks.Count; b++)
        {
            foreach (var g in blocks[b].Glyphs)
                blockOf.TryAdd(g, b);
        }

        var starts = new int[paras.Count];
        var tops = new XElement?[paras.Count];
        var offset = 0;
        for (var p = 0; p < paras.Count; p++)
        {
            starts[p] = offset;
            tops[p] = TopLevelBlock(paras[p].P, body);
            offset += paras[p].Chars.Count;
        }

        // 1. Block of every character.
        var assign = new int[paras.Count][];
        for (var p = 0; p < paras.Count; p++)
        {
            var n = paras[p].Chars.Count;
            var raw = new int[n];
            var matched = 0;
            var counts = new Dictionary<int, int>();
            for (var k = 0; k < n; k++)
            {
                var m = part.Match[starts[p] + k];
                raw[k] = m >= 0 && blockOf.TryGetValue(m, out var b) ? b : -1;
                if (m >= 0)
                    matched++;
                if (raw[k] >= 0)
                    counts[raw[k]] = counts.GetValueOrDefault(raw[k]) + 1;
            }
            assign[p] = AssignParagraph(raw, part.Match, starts[p], matched, counts);
        }

        // 2. Where each equation is: the run of neighbouring top-level blocks around the one holding most of it.
        //    Characters matched far away (repeated symbols) are stray and stay.
        var siblings = body.Elements().ToList();
        var position = new Dictionary<XElement, int>();
        for (var i = 0; i < siblings.Count; i++)
            position[siblings[i]] = i;

        var clusters = new Dictionary<int, (int From, int To)>();
        for (var b = 0; b < blocks.Count; b++)
        {
            var perTop = new Dictionary<int, int>();
            for (var p = 0; p < paras.Count; p++)
            {
                if (tops[p] is not { } top)
                    continue;
                var c = assign[p].Count(x => x == b);
                if (c > 0)
                    perTop[position[top]] = perTop.GetValueOrDefault(position[top]) + c;
            }
            if (perTop.Count == 0)
                continue;
            var peak = perTop.OrderByDescending(e => e.Value).ThenBy(e => e.Key).First().Key;
            var from = peak;
            var to = peak;
            while (perTop.ContainsKey(from - 1) || perTop.ContainsKey(from - 2))
                from = perTop.ContainsKey(from - 1) ? from - 1 : from - 2;
            while (perTop.ContainsKey(to + 1) || perTop.ContainsKey(to + 2))
                to = perTop.ContainsKey(to + 1) ? to + 1 : to + 2;
            clusters[b] = (from, to);
        }

        for (var p = 0; p < paras.Count; p++)
        {
            for (var k = 0; k < assign[p].Length; k++)
            {
                var b = assign[p][k];
                if (b < 0)
                    continue;
                if (tops[p] is not { } top || !clusters.TryGetValue(b, out var cl) || position[top] < cl.From || position[top] > cl.To)
                    assign[p][k] = -1;
            }
        }

        // Short pieces next to an equation whose letters are all still missing from it (a numerator line that the
        // alignment placed elsewhere) belong to it as well.
        AbsorbNeighbours(blocks, glyphs, paras, assign, tops, position, clusters);

        // 3. Equations that Word's text really holds: its characters, or Office Math that Word wrote for it between
        //    the text that comes before and after the equation in the PDF.
        var glyphTops = new SortedDictionary<int, int>();
        for (var p = 0; p < paras.Count; p++)
        {
            if (tops[p] is not { } top)
                continue;
            for (var k = 0; k < assign[p].Length; k++)
            {
                var m = part.Match[starts[p] + k];
                if (m >= 0 && !blockOf.ContainsKey(m))
                    glyphTops[m] = position[top];
            }
        }
        var matchedGlyphs = glyphTops.Keys.ToArray();

        var active = new bool[blocks.Count];
        var regions = new Dictionary<int, (int From, int To, bool AfterFrom)>();
        var wordMath = new Dictionary<int, List<XElement>>();
        var claimed = new HashSet<XElement>();
        for (var b = 0; b < blocks.Count; b++)
        {
            var covered = new HashSet<int>();
            var chars = 0;
            for (var p = 0; p < paras.Count; p++)
            {
                for (var k = 0; k < assign[p].Length; k++)
                {
                    if (assign[p][k] != b)
                        continue;
                    chars++;
                    var m = part.Match[starts[p] + k];
                    if (m >= 0 && blocks[b].Glyphs.Contains(m))
                        covered.Add(m);
                }
            }

            // The paragraphs between the text before and the text after the equation.
            var prev = NeighbourTop(matchedGlyphs, glyphTops, blocks[b].First, before: true);
            var next = NeighbourTop(matchedGlyphs, glyphTops, blocks[b].Glyphs.Max(), before: false);
            int from, to;
            var afterFrom = false;
            if (clusters.TryGetValue(b, out var cl))
            {
                (from, to) = cl;
            }
            else if (prev >= 0 && next >= prev && next - prev <= 8)
            {
                (from, to, afterFrom) = (prev, next, true);
            }
            else
            {
                continue;
            }

            var scanFrom = Math.Max(0, Math.Min(from, prev >= 0 && from - prev <= 3 ? prev : from) - (clusters.ContainsKey(b) ? 1 : 0));
            var scanTo = Math.Min(siblings.Count - 1, Math.Max(to, next >= 0 && next - to <= 3 ? next : to) + (clusters.ContainsKey(b) ? 1 : 0));
            var maths = new List<XElement>();
            var mathChars = 0;
            var images = 0;
            for (var i = scanFrom; i <= scanTo; i++)
            {
                // Word sometimes pastes a piece of an equation as a small picture. A line of text of its own keeps its
                // pictures: those are formulas inside that text ("r_o = [picture], so A_v = …").
                var pictures = IsProse(KeptGlyphs(siblings[i], paras, assign, part.Match, starts), glyphs)
                    ? []
                    : EquationPictures(siblings[i], blocks[b].HalfPoints);
                foreach (var run in pictures)
                {
                    if (claimed.Add(run))
                    {
                        maths.Add(run);
                        images++;
                    }
                }

                foreach (var (math, count) in WordMathOf(siblings[i], blocks[b], blocks, glyphs))
                {
                    if (claimed.Add(math))
                    {
                        maths.Add(math);
                        mathChars += count;
                    }
                }

            }

            var glyphCount = blocks[b].Glyphs.Count;
            var found = covered.Count + mathChars;
            active[b] = found >= MinBlockCoverage * glyphCount
                || (chars >= 0.8 * glyphCount && covered.Count >= 0.3 * glyphCount)
                || (images > 0 && (afterFrom || covered.Count >= 0.15 * glyphCount));
            if (!active[b])
            {
                foreach (var m in maths)
                    claimed.Remove(m);
                Log.Info(string.Create(CultureInfo.InvariantCulture,
                    $"Style restore: equation on page {blocks[b].Page} left as Word wrote it, only {found} of {glyphCount} glyphs found."));
                continue;
            }
            regions[b] = (from, to, afterFrom);
            wordMath[b] = maths;
        }

        // 4. Insert the equations (before any removal, so the anchors are still in place).
        var written = 0;
        var done = new HashSet<int>();
        var afterPointer = new Dictionary<XElement, XElement>();
        var dropTables = new HashSet<XElement>();
        foreach (var b in regions.Keys.OrderBy(b => blocks[b].First))
        {
            ct.ThrowIfCancellationRequested();
            var block = blocks[b];
            var (from, to, afterFrom) = regions[b];
            var anchor = siblings[from];
            if (anchor.Parent is null || (anchor.Name != Wx.P && anchor.Name != Wx.Tbl))
                continue;
            if (anchor.Name == Wx.Tbl && (afterFrom || !IsEquationTable(anchor, paras, assign, part.Match, starts, active)))
                continue;

            var width = TextWidthTwips(anchor, body);
            var newParas = block.Rows.Where(r => !r.Content.IsEmpty)
                .Select(r => OmmlWriter.Paragraph(r, block.HalfPoints, width)).ToList();
            if (newParas.Count == 0)
                continue;

            var kept = KeptGlyphs(anchor, paras, assign, part.Match, starts);
            var insertAfter = afterFrom
                || (anchor.Name == Wx.P && kept.Count > 0 && kept.Count(g => g < block.First) * 2 > kept.Count);
            if (insertAfter)
            {
                var last = afterPointer.TryGetValue(anchor, out var ptr) ? ptr : anchor;
                last.AddAfterSelf(newParas);
                afterPointer[anchor] = newParas[^1];
            }
            else
            {
                anchor.AddBeforeSelf(newParas);
                if (anchor.Name == Wx.P && anchor.Element(Wx.PPr)?.Element(PageBreakBefore) is { } pbb && Wx.OnOff(pbb) != false
                    && kept.Count == 0)
                {
                    // The break moves to the equation; leaving it on the anchor too would break the page twice
                    // (once here, once on the paragraph after the anchor when the anchor is removed).
                    newParas[0].Element(Wx.PPr)!.AddFirst(new XElement(PageBreakBefore));
                    pbb.Remove();
                }
            }

            if (anchor.Name == Wx.Tbl)
            {
                // A layout table of Word's (equation pieces plus a line of text): keep its text as paragraphs.
                MoveTextOutOfTable(anchor, newParas, paras, assign, part.Match, starts, block.First);
                dropTables.Add(anchor);
            }

            // Word's own partial equations and the fraction bars it drew as lines.
            var emptied = new List<XElement>();
            foreach (var math in wordMath[b])
            {
                var host = math.Ancestors(Wx.P).FirstOrDefault();
                var gone = math.Name == Wx.OMath && math.Parent?.Name == Wx.OMathPara && math.Parent.Elements(Wx.OMath).Count() == 1
                    ? math.Parent
                    : math;
                gone.Remove();
                if (host != null)
                    emptied.Add(host);
            }
            foreach (var host in emptied)
                RemoveIfEmpty(host, body);
            if (!afterFrom)
            {
                for (var i = from; i <= to; i++)
                    RemoveLineShapes(siblings[i]);
            }

            written += newParas.Count;
            done.Add(b);
        }

        // Formulas inside lines of text: only in paragraphs that no display equation touches.
        var inlineWritten = 0;
        var displayParas = new HashSet<int>();
        for (var p = 0; p < paras.Count; p++)
        {
            if (assign[p].Any(done.Contains))
                displayParas.Add(p);
        }
        foreach (var inline in inlineBlocks.OrderByDescending(b => b.First))
        {
            ct.ThrowIfCancellationRequested();
            if (WriteInline(inline, glyphs, paras, starts, part.Match, displayParas))
                inlineWritten++;
        }

        if (written == 0)
            return (0, inlineWritten);

        // 5. Remove Word's pieces of the equations: characters, then tabs around them, then emptied paragraphs/boxes.
        var touched = new List<DocPara>();
        var removedChars = new HashSet<(XElement T, int Index)>();
        for (var p = 0; p < paras.Count; p++)
        {
            var any = false;
            for (var k = 0; k < paras[p].Chars.Count; k++)
            {
                if (!done.Contains(assign[p][k]))
                    continue;
                removedChars.Add((paras[p].Chars[k].T, paras[p].Chars[k].Index));
                any = true;
            }
            if (any)
                touched.Add(paras[p]);
        }

        foreach (var para in touched)
            RemoveTabsAround(para, removedChars);
        foreach (var group in removedChars.GroupBy(c => c.T))
        {
            var t = group.Key;
            var s = t.Value;
            var drop = group.Select(c => c.Index).ToHashSet();
            var sb = new System.Text.StringBuilder(s.Length);
            for (var i = 0; i < s.Length; i++)
            {
                if (drop.Contains(i))
                {
                    if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length)
                        i++;
                    continue;
                }
                sb.Append(s[i]);
            }
            t.Value = sb.ToString();
        }

        foreach (var para in touched)
            CleanRuns(para.P);
        RemoveEmptyTextBoxes(touched);
        foreach (var para in touched)
            RemoveIfEmpty(para.P, body);
        foreach (var table in dropTables)
            table.Remove();

        return (written, inlineWritten);
    }

    /// <summary>
    /// Replaces Word's characters of a formula inside a line of text with an inline m:oMath. Word writes a square
    /// root as a stray symbol letter ("p2.5/0.256") with the overline as a separate line, and a fraction as a
    /// numerator line above, the bar as a line shape and the denominator at the end of the line.
    /// The math goes where the formula's characters are when they are one unbroken range of a paragraph (up to two
    /// unmatched characters right before it, the root sign Word wrote, go with it), else right after the character
    /// of the glyph in front of the formula; characters elsewhere must be alone in their paragraph.
    /// </summary>
    private static bool WriteInline(MathBlock inline, IReadOnlyList<PdfStyledGlyph> glyphs, List<DocPara> paras, int[] starts,
        int[] match, HashSet<int> skip)
    {
        var glyphSet = inline.Glyphs;
        var hits = new List<(int P, int K)>();
        (int P, int K) anchor = (-1, -1);
        for (var p = 0; p < paras.Count; p++)
        {
            for (var k = 0; k < paras[p].Chars.Count; k++)
            {
                var m = match[starts[p] + k];
                if (m >= 0 && glyphSet.Contains(m))
                    hits.Add((p, k));
                else if (m >= 0 && m == inline.Anchor)
                    anchor = (p, k);
            }
        }
        if (anchor.P >= 0 && hits.Count(h => Math.Abs(h.P - anchor.P) <= 1) < 0.8 * glyphSet.Count)
        {
            // The aligner could not place the pieces (Word moved them out of the line): take them from the
            // characters left unmatched right around the glyph in front of the formula.
            hits = UnmatchedPieces(inline, glyphs, paras, starts, match, anchor);
        }
        if (hits.Count == 0 || hits.Count < 0.8 * glyphSet.Count)
            return false;
        var touched = hits.Select(h => h.P).Distinct().ToList();
        if (touched.Any(skip.Contains))
            return false;

        var remove = new List<DocChar>();
        DocChar at;
        bool before;
        int host;
        var p0 = hits[0].P;
        int k0 = hits[0].K, k1 = hits[^1].K;
        if (touched.Count == 1 && Enumerable.Range(k0, k1 - k0 + 1).All(k => match[starts[p0] + k] < 0 || glyphSet.Contains(match[starts[p0] + k])))
        {
            var chars = paras[p0].Chars;
            for (var back = 0; back < 2 && k0 > 0; back++)
            {
                if (match[starts[p0] + k0 - 1] >= 0 || string.IsNullOrWhiteSpace(chars[k0 - 1].Text))
                    break;
                k0--;
            }
            remove.AddRange(chars.Skip(k0).Take(k1 - k0 + 1));
            (at, before, host) = (chars[k0], true, p0);
        }
        else
        {
            if (anchor.P < 0 || skip.Contains(anchor.P))
                return false;
            // Pieces outside the anchor's paragraph must be alone there (Word's numerator line).
            foreach (var p in touched.Where(p => p != anchor.P))
            {
                var mine = hits.Where(h => h.P == p).Select(h => h.K).ToHashSet();
                if (paras[p].Chars.Where((c, k) => !mine.Contains(k)).Any(c => !string.IsNullOrWhiteSpace(c.Text)))
                    return false;
            }
            remove.AddRange(hits.Select(h => paras[h.P].Chars[h.K]));
            (at, before, host) = (paras[anchor.P].Chars[anchor.K], false, anchor.P);
        }

        // Empty the characters (right to left within a w:t keeps the indices valid), keeping track of the place.
        var insT = at.T;
        var insIndex = before ? at.Index : at.Index + at.Length;
        foreach (var c in remove.OrderByDescending(c => c.Index))
        {
            c.T.Value = c.T.Value.Remove(c.Index, c.Length);
            if (c.T == insT && c.Index < insIndex)
                insIndex -= c.Length;
        }

        // Split the run at the place and put the math in between.
        var run = insT.Parent!;
        var math = OmmlWriter.Inline(inline.Rows[0], inline.HalfPoints);
        var text = insT.Value;
        if (insIndex <= 0 && !insT.ElementsBeforeSelf().Any(e => e.Name != Wx.RPr))
        {
            run.AddBeforeSelf(math);
        }
        else if (insIndex >= text.Length && !insT.ElementsAfterSelf().Any())
        {
            run.AddAfterSelf(math);
        }
        else
        {
            var clone = new XElement(run);
            var cloneT = clone.Elements().ElementAt(run.Elements().ToList().IndexOf(insT));
            foreach (var e in cloneT.ElementsBeforeSelf().Where(e => e.Name != Wx.RPr).ToList())
                e.Remove();
            cloneT.Value = text[Math.Min(insIndex, text.Length)..];
            insT.Value = text[..Math.Min(insIndex, text.Length)];
            foreach (var e in insT.ElementsAfterSelf().ToList())
                e.Remove();
            run.AddAfterSelf(math);
            math.AddAfterSelf(clone);
        }
        foreach (var t in remove.Select(c => c.T).Append(insT).Distinct())
            t.SetAttributeValue(XNamespace.Xml + "space", "preserve");
        foreach (var t in run.Parent!.Descendants(Wx.T).Where(t => t.Attribute(XNamespace.Xml + "space") is null).ToList())
            t.SetAttributeValue(XNamespace.Xml + "space", "preserve");

        // The bar or overline that Word drew as a separate line, here or in an empty paragraph next to it.
        var span = inline.Glyphs.Select(g => glyphs[g]).ToList();
        var width = span.Max(g => g.Left + g.Width) - span.Min(g => g.Left);
        var hostP = paras[host].P;
        foreach (var p in touched.Append(host).Distinct())
        {
            CleanRuns(paras[p].P);
            RemoveLineShapes(paras[p].P, width);
        }
        // Word's tab that skipped the room of the formula on the line.
        foreach (var side in new[] { math.ElementsAfterSelf().FirstOrDefault(), math.ElementsBeforeSelf().LastOrDefault() })
        {
            if (side?.Name == Wx.R && side.Elements().Any(e => e.Name == TabName) && side.Elements().All(e => e.Name == TabName || e.Name == Wx.RPr))
                side.Remove();
        }
        foreach (var p in touched.Where(p => p != host))
        {
            if (paras[p].P.Parent is { } parent)
                RemoveIfEmpty(paras[p].P, parent);
        }
        foreach (var near in new[] { hostP.ElementsBeforeSelf().LastOrDefault(), hostP.ElementsAfterSelf().FirstOrDefault() })
        {
            if (near is null || near.Name != Wx.P || near.Descendants(Wx.T).Any(t => t.Value.Trim().Length > 0))
                continue;
            RemoveLineShapes(near, width);
            if (near.Parent is { } parent)
                RemoveIfEmpty(near, parent);
        }
        TrimTrailingSpace(hostP);
        return true;
    }

    /// <summary>
    /// Unmatched characters in the anchor's paragraph (after the anchor) and the paragraphs right before and after
    /// it that spell exactly the formula's glyphs (as a multiset); empty when they do not.
    /// </summary>
    private static List<(int P, int K)> UnmatchedPieces(MathBlock inline, IReadOnlyList<PdfStyledGlyph> glyphs,
        List<DocPara> paras, int[] starts, int[] match, (int P, int K) anchor)
    {
        var need = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var g in inline.Glyphs)
            need[glyphs[g].Text] = need.GetValueOrDefault(glyphs[g].Text) + 1;
        var result = new List<(int P, int K)>();
        foreach (var p in new[] { anchor.P - 1, anchor.P, anchor.P + 1 })
        {
            if (p < 0 || p >= paras.Count)
                continue;
            for (var k = p == anchor.P ? anchor.K + 1 : 0; k < paras[p].Chars.Count; k++)
            {
                var text = paras[p].Chars[k].Text;
                if (match[starts[p] + k] >= 0 || !need.TryGetValue(text, out var n) || n == 0)
                    continue;
                need[text] = n - 1;
                result.Add((p, k));
            }
        }
        return need.Values.All(n => n == 0) ? result : [];
    }

    /// <summary>Spaces left at the end of a paragraph by a removed piece (" … R_B" → " …").</summary>
    private static void TrimTrailingSpace(XElement p)
    {
        var last = p.Descendants(Wx.T).LastOrDefault();
        if (last is null || last.ElementsAfterSelf().Any() || last.Parent?.ElementsAfterSelf().Any(e => e.Name != Wx.R || e.Elements().Any(c => c.Name != Wx.RPr)) == true)
            return;
        last.Value = last.Value.TrimEnd(' ');
    }

    /// <summary>Glyph indices of the characters of a top-level block that stay (outside text boxes).</summary>
    private static List<int> KeptGlyphs(XElement top, List<DocPara> paras, int[][] assign, int[] match, int[] starts)
    {
        var result = new List<int>();
        for (var p = 0; p < paras.Count; p++)
        {
            if (Wx.InTextBox(paras[p].P) || !paras[p].P.AncestorsAndSelf().Contains(top))
                continue;
            for (var k = 0; k < assign[p].Length; k++)
            {
                if (assign[p][k] < 0 && match[starts[p] + k] >= 0)
                    result.Add(match[starts[p] + k]);
            }
        }
        return result;
    }

    /// <summary>Kept characters that read as running text: two or more lowercase words.</summary>
    private static bool IsProse(List<int> kept, IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        if (kept.Count < 12)
            return false;
        var text = string.Concat(kept.OrderBy(g => g).Select(g => glyphs[g].Text));
        return System.Text.RegularExpressions.Regex.Matches(text, @"\p{Ll}{3,}").Count >= 2;
    }

    /// <summary>A table that Word built from equation pieces: most of its matched characters belong to equations.</summary>
    private static bool IsEquationTable(XElement table, List<DocPara> paras, int[][] assign, int[] match, int[] starts, bool[] active)
    {
        var inMath = 0;
        var matched = 0;
        for (var p = 0; p < paras.Count; p++)
        {
            if (!paras[p].P.Ancestors(Wx.Tbl).Contains(table))
                continue;
            for (var k = 0; k < assign[p].Length; k++)
            {
                if (match[starts[p] + k] < 0)
                    continue;
                matched++;
                if (assign[p][k] >= 0 && active[assign[p][k]])
                    inMath++;
            }
        }
        return matched > 0 && inMath * 2 >= matched;
    }

    /// <summary>Moves the paragraphs of a table that keep text in front of or behind the new equation paragraphs.</summary>
    private static void MoveTextOutOfTable(XElement table, List<XElement> newParas, List<DocPara> paras, int[][] assign,
        int[] match, int[] starts, int first)
    {
        var last = newParas[^1];
        for (var p = 0; p < paras.Count; p++)
        {
            var para = paras[p];
            if (Wx.InTextBox(para.P) || para.P.Parent?.Name != Wx.Ns + "tc" || !para.P.Ancestors(Wx.Tbl).Contains(table))
                continue;
            var kept = new List<int>();
            for (var k = 0; k < assign[p].Length; k++)
            {
                if (assign[p][k] < 0 && match[starts[p] + k] >= 0)
                    kept.Add(match[starts[p] + k]);
            }
            if (kept.Count == 0)
                continue;

            var cell = para.P.Parent;
            para.P.Remove();
            if (!cell.Elements(Wx.P).Any())
                cell.Add(new XElement(Wx.P));
            if (kept.Count(g => g < first) * 2 > kept.Count)
            {
                newParas[0].AddBeforeSelf(para.P);
            }
            else
            {
                last.AddAfterSelf(para.P);
                last = para.P;
            }
        }
    }

    /// <summary>
    /// Adds to an equation the short paragraphs right next to it whose characters are all among the equation's
    /// glyphs that no other character took (Word wrote a numerator line that the alignment matched elsewhere).
    /// </summary>
    private static void AbsorbNeighbours(IReadOnlyList<MathBlock> blocks, IReadOnlyList<PdfStyledGlyph> glyphs,
        List<DocPara> paras, int[][] assign, XElement?[] tops, Dictionary<XElement, int> position,
        Dictionary<int, (int From, int To)> clusters)
    {
        foreach (var b in clusters.Keys.ToList())
        {
            var missing = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var g in blocks[b].Glyphs)
                missing[glyphs[g].Text] = missing.GetValueOrDefault(glyphs[g].Text) + 1;
            for (var p = 0; p < paras.Count; p++)
            {
                for (var k = 0; k < assign[p].Length; k++)
                {
                    if (assign[p][k] == b && missing.TryGetValue(paras[p].Chars[k].Text, out var c) && c > 0)
                        missing[paras[p].Chars[k].Text] = c - 1;
                }
            }

            var (from, to) = clusters[b];
            for (var p = 0; p < paras.Count; p++)
            {
                var chars = paras[p].Chars;
                if (tops[p] is not { } top || chars.Count == 0 || chars.Count > 40 || assign[p].Any(x => x >= 0))
                    continue;
                var at = position[top];
                if (at < from - 1 || at > to + 1 || HasWord(chars))
                    continue;

                var need = chars.GroupBy(c => c.Text).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
                if (!need.All(e => missing.GetValueOrDefault(e.Key) >= e.Value))
                    continue;
                foreach (var e in need)
                    missing[e.Key] -= e.Value;
                Array.Fill(assign[p], b);
                from = Math.Min(from, at);
                to = Math.Max(to, at);
            }
            clusters[b] = (from, to);
        }
    }

    /// <summary>True when the characters hold a lowercase word of three or more letters (text, not an equation piece).</summary>
    private static bool HasWord(List<DocChar> chars)
    {
        var run = 0;
        for (var k = 0; k < chars.Count; k++)
        {
            var adjacent = k > 0 && chars[k].Pos == chars[k - 1].Pos + 1;
            var lower = chars[k].Text.Length == 1 && char.IsLower(chars[k].Text[0]) && chars[k].VertAlign == 0;
            run = lower ? (adjacent ? run + 1 : 1) : 0;
            if (run >= 3)
                return true;
        }
        return false;
    }

    /// <summary>Office Math that Word wrote for (part of) an equation: all its characters are glyphs of the block.</summary>
    private static List<(XElement Math, int Count)> WordMathOf(XElement top, MathBlock block, IReadOnlyList<MathBlock> all,
        IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        var result = new List<(XElement, int)>();
        foreach (var math in top.DescendantsAndSelf(Wx.OMath).ToList())
        {
            var text = string.Concat(math.Descendants(Wx.Om + "t").Select(t => t.Value)).Where(c => !char.IsWhiteSpace(c)).ToList();
            if (text.Count < 2)
                continue;
            var found = Contained(text, block, glyphs);
            if (found < 0.8 * text.Count)
                continue;
            // A math zone that belongs better to another equation is that one's (a document converted before
            // holds the equations written then; a long neighbour can contain all the characters of a short one).
            if (all.Any(other => other != block && Contained(text, other, glyphs) > found))
                continue;
            result.Add((math, found));
        }
        return result;
    }

    /// <summary>How many of the characters are glyphs of the block (as a multiset).</summary>
    private static int Contained(List<char> text, MathBlock block, IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        var left = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var g in block.Glyphs)
            left[glyphs[g].Text] = left.GetValueOrDefault(glyphs[g].Text) + 1;
        var found = 0;
        foreach (var c in text)
        {
            var key = c.ToString();
            if (left.TryGetValue(key, out var n) && n > 0)
            {
                left[key] = n - 1;
                found++;
            }
        }
        return found;
    }

    /// <summary>Runs with a small picture (at most about four lines tall): Word's image of an equation piece.</summary>
    private static List<XElement> EquationPictures(XElement top, int halfPoints)
    {
        var maxCy = (long)(4.5 * halfPoints / 2.0 * 12700);
        var result = new List<XElement>();
        foreach (var run in top.Descendants(Wx.R).Where(r => r.Elements(Drawing).Any()))
        {
            var drawing = run.Element(Drawing)!;
            var inline = drawing.Element(WpInline) ?? drawing.Element(WpAnchor);
            if (inline is null || !drawing.Descendants(Blip).Any())
                continue;
            var extent = inline.Element(WpExtent);
            if (extent is null || !long.TryParse((string?)extent.Attribute("cy"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cy))
                continue;
            if (cy <= maxCy)
                result.Add(run);
        }
        return result;
    }

    /// <summary>
    /// Position of the top-level block that holds the text right before (or after) a glyph index in the PDF; -1 when
    /// there is none.
    /// </summary>
    private static int NeighbourTop(int[] matched, SortedDictionary<int, int> glyphTops, int glyph, bool before)
    {
        var i = Array.BinarySearch(matched, glyph);
        if (i < 0)
            i = ~i;
        else if (!before)
            i++;
        var j = before ? i - 1 : i;
        return j >= 0 && j < matched.Length ? glyphTops[matched[j]] : -1;
    }

    /// <summary>Removes flat line shapes (Word's drawings of fraction bars) from an equation's paragraphs.</summary>
    private static void RemoveLineShapes(XElement top, double? widthPt = null)
    {
        foreach (var run in top.Descendants(Wx.R).Where(r => r.Elements().Any(e => e.Name == Drawing || e.Name == Wx.AlternateContent)).ToList())
        {
            if (run.Parent is null || run.Descendants(Blip).Any())
                continue;
            if (run.Descendants(Wx.TxbxContent).Any(b => b.Descendants(Wx.T).Any(t => t.Value.Trim().Length > 0)))
                continue;
            var extent = run.Descendants(WpExtent).FirstOrDefault();
            if (extent is null || !long.TryParse((string?)extent.Attribute("cy"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cy))
                continue;
            if (cy > FlatShapeEmu)
                continue;
            if (widthPt is { } w)
            {
                // Only the line of this formula (a root's overline), not a rule elsewhere in the paragraph.
                if (!long.TryParse((string?)extent.Attribute("cx"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cx)
                    || Math.Abs(cx / 12700.0 - w) > 0.3 * w + 2)
                    continue;
            }
            run.Remove();
        }
    }

    /// <summary>Which characters of a paragraph belong to a block (block index) and which stay (-1).</summary>
    private static int[] AssignParagraph(int[] raw, int[] match, int offset, int matched, Dictionary<int, int> counts)
    {
        var n = raw.Length;
        var result = new int[n];
        Array.Fill(result, -1);
        if (counts.Count == 0)
            return result;

        var (dominant, count) = counts.OrderByDescending(p => p.Value).First();
        if (count >= WholeParagraphShare * matched)
        {
            Array.Fill(result, dominant);
            return result;
        }

        // Runs of one block (unmatched characters inside a run belong to it); short runs are stray matches.
        var k = 0;
        while (k < n)
        {
            if (raw[k] < 0)
            {
                k++;
                continue;
            }
            var b = raw[k];
            var end = k;
            var length = 0;
            for (var j = k; j < n; j++)
            {
                if (raw[j] == b)
                {
                    end = j;
                    length++;
                }
                else if (raw[j] >= 0 || match[offset + j] >= 0)
                {
                    break;
                }
            }
            if (length >= MinRemovedRun)
            {
                for (var j = k; j <= end; j++)
                    result[j] = b;
            }
            k = end + 1;
        }
        return result;
    }

    /// <summary>Text width of the section that holds <paramref name="block"/> (page width minus margins), in twips.</summary>
    private static int TextWidthTwips(XElement block, XElement body)
    {
        var sectPr = block.ElementsAfterSelf(Wx.P).Select(p => p.Element(Wx.PPr)?.Element(SectPr)).FirstOrDefault(s => s != null)
            ?? body.Element(SectPr);
        var w = ParseTwips(sectPr?.Element(PgSz)?.Attribute(Wx.Ns + "w")?.Value);
        var left = ParseTwips(sectPr?.Element(PgMar)?.Attribute(Wx.Ns + "left")?.Value);
        var right = ParseTwips(sectPr?.Element(PgMar)?.Attribute(Wx.Ns + "right")?.Value);
        if (w is > 0 && left is >= 0 && right is >= 0 && w - left - right > 1440)
            return w.Value - left.Value - right.Value;
        return 9026;
    }

    private static int? ParseTwips(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>Removes the tabs that only positioned the removed equation pieces (no kept text on one side).</summary>
    private static void RemoveTabsAround(DocPara para, HashSet<(XElement T, int Index)> removed)
    {
        // Tokens in reading order: true/false = kept/removed visible character, null = tab.
        var tokens = new List<(XElement? Tab, bool? Kept)>();
        foreach (var run in para.Runs)
        {
            if (run.Parent is null)
                continue;
            foreach (var child in run.Elements())
            {
                if (child.Name == TabName)
                {
                    tokens.Add((child, null));
                }
                else if (child.Name == Wx.T)
                {
                    var s = child.Value;
                    for (var i = 0; i < s.Length; i++)
                    {
                        if (!char.IsWhiteSpace(s[i]) && !char.IsLowSurrogate(s[i]))
                            tokens.Add((null, !removed.Contains((child, i))));
                    }
                }
            }
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Tab is not { } tab)
                continue;
            bool? previous = null, next = null;
            for (var j = i - 1; j >= 0 && previous == null; j--)
                previous = tokens[j].Kept;
            for (var j = i + 1; j < tokens.Count && next == null; j++)
                next = tokens[j].Kept;
            if (previous != true || next != true)
                tab.Remove();
        }
    }

    /// <summary>Drops emptied w:t elements and runs left with nothing but properties.</summary>
    private static void CleanRuns(XElement p)
    {
        foreach (var t in p.Descendants(Wx.T).Where(t => t.Value.Length == 0).ToList())
            t.Remove();
        foreach (var r in p.Descendants(Wx.R).Where(r => !r.Elements().Any(e => e.Name != Wx.RPr)).ToList())
            r.Remove();
    }

    private static bool HasVisibleContent(XElement p) =>
        p.Descendants(Wx.T).Any(t => t.Value.Trim().Length > 0)
        || p.Descendants().Any(e => e.Name == Drawing || e.Name == Pict || e.Name == ObjectName || e.Name == Wx.OMath
            || e.Name == Wx.FldChar || e.Name == Wx.FldSimple || e.Name == Wx.InstrText);

    /// <summary>Text boxes whose paragraphs are all empty now (equation pieces) are removed with their drawing.</summary>
    private static void RemoveEmptyTextBoxes(List<DocPara> touched)
    {
        var boxes = touched.Select(p => p.P.Ancestors(Wx.TxbxContent).FirstOrDefault()).Where(b => b != null).Distinct().ToList();
        foreach (var box in boxes)
        {
            if (box!.Parent is null || box.Descendants(Wx.P).Any(HasVisibleContent))
                continue;

            // The run that holds the shape (w:drawing, mc:AlternateContent or w:pict).
            var run = box.Ancestors(Wx.R).LastOrDefault(r => r.Ancestors(Wx.TxbxContent).All(a => a != box));
            run ??= box.Ancestors(Wx.R).FirstOrDefault();
            if (run is null)
                continue;
            var choiceBoxes = run.Descendants(Wx.TxbxContent).Where(b => !b.Ancestors(Wx.Fallback).Any()).ToList();
            if (choiceBoxes.Any(b => b.Descendants(Wx.P).Any(HasVisibleContent)) || run.Descendants(Blip).Any())
                continue;
            run.Remove();
        }
    }

    /// <summary>Removes a paragraph that holds nothing any more; a section break or field keeps it.</summary>
    private static void RemoveIfEmpty(XElement p, XElement body)
    {
        if (p.Parent is null || Wx.InTextBox(p) || HasVisibleContent(p) || p.Element(Wx.PPr)?.Element(SectPr) != null)
            return;
        if (p.Parent == body || p.Parent?.Name == Wx.Ns + "sdtContent")
        {
            if (p.Element(Wx.PPr)?.Element(PageBreakBefore) is { } pbb && Wx.OnOff(pbb) != false
                && p.ElementsAfterSelf().FirstOrDefault() is { } next && next.Name == Wx.P)
            {
                var pPr = next.Element(Wx.PPr);
                if (pPr is null)
                    next.AddFirst(pPr = new XElement(Wx.PPr));
                if (pPr.Element(PageBreakBefore) is null)
                {
                    var anchor = pPr.Elements().LastOrDefault(e => e.Name == Wx.PStyle || e.Name.LocalName is "keepNext" or "keepLines");
                    if (anchor is not null)
                        anchor.AddAfterSelf(new XElement(PageBreakBefore));
                    else
                        pPr.AddFirst(new XElement(PageBreakBefore));
                }
            }
            p.Remove();
        }
    }
}
