using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ZapDocs.Converters.PdfStyle;

/// <summary>
/// Finds the display equations of a PDF (LaTeX \[ \], equation, align …) and reads their structure back from the glyph
/// positions and the fraction bars: fractions, sub/superscripts (nested), square roots and growing brackets.
/// Word's PDF reflow breaks such equations into separate lines, tabs and text boxes; the result of this reader is
/// written as Office Math instead (see DocxStyleRestorer.Math).
/// </summary>
internal static class PdfMathReader
{
    /// <summary>A glyph or an already built fraction/radical with its box (PDF coordinates, y up).</summary>
    private sealed class Item
    {
        public double Left, Right, Bottom, Top, Baseline, Size;
        public int Glyph = -1;
        public string Text = string.Empty;
        public bool Italic, Bold;
        public MathNode? Node;
        public readonly List<int> Glyphs = [];
        public bool Seed;
        public bool Grown;

        public bool IsGlyph => Glyph >= 0;

        public double Center => (Left + Right) / 2;
    }

    private sealed class Row
    {
        public readonly List<Item> Items = [];
        public double Baseline;
        public int Seeds;

        public double Left => Items.Min(i => i.Left);

        public double Right => Items.Max(i => i.Right);

        public double Top => Items.Max(i => i.Top);

        public double Bottom => Items.Min(i => i.Bottom);
    }

    private static readonly Regex EquationNumber = new(
        @"^\(\s*[0-9A-Za-z][0-9A-Za-z.\-–:,]*\s*\)$", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> Delimiters = new(StringComparer.Ordinal)
    {
        "(", ")", "[", "]", "{", "}", "|", "∥", "√", "⌊", "⌋", "⌈", "⌉", "⟨", "⟩",
    };

    private static readonly HashSet<string> MathWords = new(StringComparer.Ordinal)
    {
        "ln", "log", "exp", "sin", "cos", "tan", "cot", "sec", "csc", "max", "min", "lim", "det", "sup", "inf", "mod",
        "arg", "deg", "dim", "gcd", "hom", "ker", "sinh", "cosh", "tanh", "arcsin", "arccos", "arctan", "for", "and",
        "if", "otherwise", "where", "with",
    };

    /// <summary>Reads every display equation block of the PDF, in reading order.</summary>
    public static List<MathBlock> Read(PdfStyleMap map)
    {
        var glyphs = map.Glyphs;
        var result = new List<MathBlock>();
        if (glyphs.Count == 0)
            return result;

        var body = map.BodyStyle.SizePt;
        if (!(body > 3))
            body = 10;
        if (!TextColumn(glyphs, body, out var xl, out var xr))
            return result;

        var byPage = new Dictionary<int, List<int>>();
        for (var i = 0; i < glyphs.Count; i++)
        {
            if (!byPage.TryGetValue(glyphs[i].Page, out var list))
                byPage[glyphs[i].Page] = list = [];
            list.Add(i);
        }

        var rulesByPage = map.Rules.GroupBy(r => r.Page).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var (page, indices) in byPage.OrderBy(p => p.Key))
        {
            var rules = rulesByPage.TryGetValue(page, out var r) ? r : [];
            result.AddRange(ReadPage(glyphs, indices, rules, page, body, xl, xr));
        }

        return result;
    }

    /// <summary>Left text margin (most common line start) and right margin of the body text.</summary>
    private static bool TextColumn(IReadOnlyList<PdfStyledGlyph> glyphs, double body, out double left, out double right)
    {
        var starts = new Dictionary<int, int>();
        var rights = new List<double>();
        foreach (var g in glyphs)
        {
            if (Math.Abs(g.Style.SizePt - body) > 0.6)
                continue;
            rights.Add(g.Left + g.Width);
            if (g.LineStart)
            {
                var key = (int)Math.Round(g.Left);
                starts[key] = starts.GetValueOrDefault(key) + 1;
            }
        }

        left = right = 0;
        if (starts.Count == 0 || rights.Count < 20)
            return false;
        left = starts.OrderByDescending(p => p.Value).ThenBy(p => p.Key).First().Key;
        rights.Sort();
        right = rights[(int)Math.Floor(0.98 * (rights.Count - 1))];
        return right - left > 10 * body;
    }

    private static List<MathBlock> ReadPage(IReadOnlyList<PdfStyledGlyph> glyphs, List<int> indices,
        List<PdfHorizontalRule> rules, int page, double body, double xl, double xr)
    {
        var width = xr - xl;
        var items = new List<Item>(indices.Count);
        foreach (var i in indices)
        {
            var g = glyphs[i];
            var size = g.Style.SizePt > 0 ? g.Style.SizePt : body;
            var item = new Item
            {
                Glyph = i,
                Text = g.Text,
                Left = g.Left,
                Right = g.Left + Math.Max(g.Width, 0.2 * size),
                Baseline = g.Baseline,
                Bottom = g.Baseline - 0.22 * size,
                Top = g.Baseline + 0.72 * size,
                Size = size,
                Italic = g.Style.Italic,
                Bold = g.Style.Bold,
            };
            if (Delimiters.Contains(g.Text) && !double.IsNaN(g.InkBottom))
            {
                // Delimiters are centred on the math axis; big (cmex) ones are drawn from a baseline at their top.
                item.Bottom = g.InkBottom;
                item.Top = g.InkTop;
                item.Baseline = (g.InkBottom + g.InkTop) / 2 - 0.25 * size;
                item.Grown = g.InkTop - g.InkBottom > 1.3 * size;
            }
            item.Glyphs.Add(i);
            items.Add(item);
        }

        // 1. Fractions and radicals, innermost (shortest bar) first.
        var bars = rules.Where(r => r.Length <= 0.6 * width).OrderBy(r => r.Length).ToList();
        var longRules = rules.Where(r => r.Length >= 0.4 * width).ToList();
        foreach (var bar in bars)
        {
            // Table rules (\hline, booktabs) come in sets of the same width: not fraction bars.
            if (rules.Any(r => !r.Equals(bar) && Math.Abs(r.Left - bar.Left) <= 0.5 && Math.Abs(r.Right - bar.Right) <= 0.5
                    && Math.Abs(r.Y - bar.Y) <= 12 * body))
                continue;
            if (!TryRadical(items, bar, body) )
                TryFraction(items, bar, body);
        }

        // 2. Rows.
        var rows = BuildRows(items, body);

        // 3. Display rows.
        var display = new bool[rows.Count];
        var numbers = new int[rows.Count];
        for (var k = 0; k < rows.Count; k++)
        {
            numbers[k] = NumberStart(rows[k], body, xr);
            display[k] = IsDisplay(rows[k], numbers[k], body, xl, xr, longRules);
        }

        // Rows next to a display row that are indented and hold an equation belong to it (align environments).
        for (var changed = true; changed;)
        {
            changed = false;
            for (var k = 0; k < rows.Count; k++)
            {
                if (display[k] || !Continues(rows[k], body, xl, longRules))
                    continue;
                var near = (k > 0 && display[k - 1] && rows[k - 1].Baseline - rows[k].Baseline <= 2.8 * body)
                    || (k + 1 < rows.Count && display[k + 1] && rows[k].Baseline - rows[k + 1].Baseline <= 2.8 * body);
                if (near)
                {
                    display[k] = true;
                    changed = true;
                }
            }
        }

        // 4. Blocks: consecutive display rows.
        var blocks = new List<MathBlock>();
        MathBlock? current = null;
        var hp = (int)Math.Round(body * 2, MidpointRounding.AwayFromZero);
        for (var k = 0; k < rows.Count; k++)
        {
            if (!display[k])
            {
                current = null;
                continue;
            }

            if (current == null || rows[k - 1].Baseline - rows[k].Baseline > 3.5 * body)
            {
                current = new MathBlock { Page = page, HalfPoints = hp };
                blocks.Add(current);
            }

            var row = rows[k];
            var main = numbers[k] >= 0 ? row.Items.Take(numbers[k]).ToList() : row.Items;
            var number = numbers[k] >= 0 ? string.Concat(row.Items.Skip(numbers[k]).Select(i => i.Text)) : null;
            var mathRow = new MathRow { Content = BuildSeq(main), Number = number };
            foreach (var item in row.Items)
            {
                mathRow.Glyphs.AddRange(item.Glyphs);
                foreach (var g in item.Glyphs)
                    current.Glyphs.Add(g);
            }
            current.Rows.Add(mathRow);
        }

        // 5. Roots and fractions inside lines of text ("v_IN − 1.5 = √(2.5/0.256) = 3.12 V, which is …").
        for (var k = 0; k < rows.Count; k++)
        {
            // Only rules right next to the line make it a table row here: a figure's axes far above and a rule far
            // below do not.
            if (display[k] || InTable(rows[k], longRules, body, 3))
                continue;
            var ordered = rows[k].Items.OrderBy(i => i.Left).ToList();
            for (var n = 0; n < ordered.Count; n++)
            {
                var item = ordered[n];
                if (item.Node is not (MathRadical or MathFraction))
                    continue;
                var anchor = -1;
                for (var j = n - 1; j >= 0 && anchor < 0; j--)
                {
                    if (ordered[j].IsGlyph)
                        anchor = ordered[j].Glyph;
                }
                var seq = new MathSeq();
                seq.Items.Add(item.Node!);
                var row = new MathRow { Content = seq };
                row.Glyphs.AddRange(item.Glyphs);
                var inline = new MathBlock
                {
                    Page = page,
                    HalfPoints = (int)Math.Round(Math.Max(item.Size, body) * 2, MidpointRounding.AwayFromZero),
                    Inline = true,
                    Anchor = anchor,
                };
                inline.Rows.Add(row);
                foreach (var g in item.Glyphs)
                    inline.Glyphs.Add(g);
                blocks.Add(inline);
            }
        }

        return blocks.Where(b => b.Rows.Any(r => !r.Content.IsEmpty)).OrderBy(b => b.First).ToList();
    }

    // ---- fractions and radicals ----------------------------------------------------------------------------------

    private static bool InSpan(Item item, double left, double right, double tolerance) =>
        item.Left >= left - tolerance && item.Right <= right + tolerance;

    private static void TryFraction(List<Item> items, PdfHorizontalRule bar, double body)
    {
        var tol = 0.15 * body;
        var span = items.Where(i => InSpan(i, bar.Left, bar.Right, tol)).ToList();
        if (span.Count < 2)
            return;

        var num = Grow(span, span.Where(i => i.Bottom >= bar.Y - 0.15 * body && i.Bottom <= bar.Y + 0.55 * body).ToList(),
            i => i.Bottom >= bar.Y - 0.1 * body, body);
        var den = Grow(span, span.Where(i => i.Top <= bar.Y + 0.15 * body && i.Top >= bar.Y - 0.6 * body).ToList(),
            i => i.Top <= bar.Y + 0.1 * body, body);
        if (num.Count == 0 || den.Count == 0 || num.Intersect(den).Any())
            return;
        if (RunsOn(items, num, bar, body) || RunsOn(items, den, bar, body))
            return;
        if (HasTextWord(num) || HasTextWord(den))
            return;

        // The bar is as wide as the wider part, and both parts are centred on it (circuit wires with labels are not).
        var nl = num.Min(i => i.Left);
        var nr = num.Max(i => i.Right);
        var dl = den.Min(i => i.Left);
        var dr = den.Max(i => i.Right);
        var widest = Math.Max(nr - nl, dr - dl);
        if (widest < 0.55 * bar.Length - 1.5 || widest > bar.Length + 2 * tol)
            return;
        var mid = (bar.Left + bar.Right) / 2;
        if (Math.Abs((nl + nr) / 2 - mid) > 0.25 * bar.Length + 1 || Math.Abs((dl + dr) / 2 - mid) > 0.25 * bar.Length + 1)
            return;

        var size = num.Concat(den).Max(i => i.Size);
        var frac = new Item
        {
            Left = Math.Min(bar.Left, Math.Min(nl, dl)),
            Right = Math.Max(bar.Right, Math.Max(nr, dr)),
            Top = num.Max(i => i.Top),
            Bottom = den.Min(i => i.Bottom),
            Baseline = bar.Y - 0.25 * size,
            Size = size,
            Node = new MathFraction(BuildSeq(num), BuildSeq(den)) { Scale = size <= 0.85 * body ? size / body : 1 },
            Seed = true,
        };
        Absorb(items, frac, num.Concat(den));
    }

    /// <summary>
    /// Text that continues on the same baseline right outside the bar: the "numerator" is a line of text above (or
    /// below) a rule, not part of a fraction.
    /// </summary>
    private static bool RunsOn(List<Item> items, List<Item> part, PdfHorizontalRule bar, double body)
    {
        var baselines = part.Where(i => i.Seed || i.Node != null || i.Size >= 0.9 * body).Select(i => i.Baseline).ToList();
        if (baselines.Count == 0)
            baselines = part.Select(i => i.Baseline).ToList();
        var left = part.Min(i => i.Left);
        var right = part.Max(i => i.Right);
        return items.Any(i => !part.Contains(i)
            && baselines.Any(b => Math.Abs(i.Baseline - b) <= 0.2 * body)
            && ((i.Right <= left + 0.1 * body && i.Right >= Math.Min(left, bar.Left) - 0.4 * body)
                || (i.Left >= right - 0.1 * body && i.Left <= Math.Max(right, bar.Right) + 0.4 * body)));
    }

    /// <summary>An upright lowercase word of four or more letters: table or body text, not a numerator.</summary>
    private static bool HasTextWord(List<Item> part)
    {
        var run = 0;
        Item? previous = null;
        foreach (var i in part.OrderBy(i => i.Left))
        {
            var letter = i.IsGlyph && !i.Italic && i.Text.Length == 1 && char.IsLower(i.Text[0]);
            var adjacent = previous != null && i.Left - previous.Right < 0.15 * i.Size;
            run = letter ? (adjacent && run > 0 ? run + 1 : 1) : 0;
            if (run >= 4)
                return true;
            previous = i;
        }
        return false;
    }

    /// <summary>A bar that starts at the top right of a radical sign: the radicand is the content under it.</summary>
    private static bool TryRadical(List<Item> items, PdfHorizontalRule bar, double body)
    {
        var sign = items.FirstOrDefault(i => i.IsGlyph && i.Text == "√"
            && Math.Abs(i.Right - bar.Left) <= 0.4 * body && Math.Abs(bar.Y - i.Top) <= 0.6 * i.Size);
        if (sign == null)
            return false;

        var span = items.Where(i => i != sign && InSpan(i, bar.Left, bar.Right, 0.15 * body) && i.Top <= bar.Y + 0.2 * body).ToList();
        var under = Grow(span, span.Where(i => i.Top >= bar.Y - 0.9 * body).ToList(), _ => true, body);
        if (under.Count == 0)
            return false;

        var rad = new Item
        {
            Left = sign.Left,
            Right = Math.Max(bar.Right, under.Max(i => i.Right)),
            Top = bar.Y,
            Bottom = Math.Min(sign.Bottom, under.Min(i => i.Bottom)),
            Baseline = Median(under.Where(i => i.Seed || Math.Abs(i.Size - body) < 0.6).Select(i => i.Baseline).DefaultIfEmpty(under[0].Baseline)),
            Size = Math.Max(sign.Size, under.Max(i => i.Size)),
            Node = new MathRadical(BuildSeq(under)),
            Seed = true,
        };
        Absorb(items, rad, under.Append(sign));
        return true;
    }

    /// <summary>Adds the items of <paramref name="span"/> that overlap the vertical range of <paramref name="core"/> (its scripts).</summary>
    private static List<Item> Grow(List<Item> span, List<Item> core, Func<Item, bool> side, double body)
    {
        if (core.Count == 0)
            return core;
        var set = new HashSet<Item>(core);
        for (var changed = true; changed;)
        {
            changed = false;
            var bottom = set.Min(i => i.Bottom) - 0.1 * body;
            var top = set.Max(i => i.Top) + 0.1 * body;
            foreach (var i in span)
            {
                if (set.Contains(i) || !side(i) || i.Top < bottom || i.Bottom > top)
                    continue;
                // Not the line above or below (an inline fraction leaves little room between the lines): a piece
                // sits within about half a line of the baselines already taken, scripts included.
                if (!set.Any(o => Math.Abs(o.Baseline - i.Baseline) <= 0.6 * body))
                    continue;
                set.Add(i);
                changed = true;
            }
        }
        return span.Where(set.Contains).ToList();
    }

    private static void Absorb(List<Item> items, Item composite, IEnumerable<Item> parts)
    {
        var used = parts.ToList();
        foreach (var p in used)
            composite.Glyphs.AddRange(p.Glyphs);
        var index = items.IndexOf(used[0]);
        foreach (var p in used)
            items.Remove(p);
        items.Insert(Math.Clamp(index, 0, items.Count), composite);
    }

    // ---- rows -----------------------------------------------------------------------------------------------------

    private static List<Row> BuildRows(List<Item> items, double body)
    {
        foreach (var i in items)
        {
            if (i.IsGlyph)
                i.Seed = i.Size >= 0.9 * body && i.Size <= 1.3 * body && !IsBigSymbol(i, body) && !i.Grown;
        }

        var rows = new List<Row>();
        foreach (var seed in items.Where(i => i.Seed).OrderByDescending(i => i.Baseline))
        {
            var row = rows.Count > 0 ? rows[^1] : null;
            if (row == null || row.Baseline - seed.Baseline > 0.3 * body)
            {
                row = new Row { Baseline = seed.Baseline };
                rows.Add(row);
            }
            row.Items.Add(seed);
            row.Seeds++;
            row.Baseline += (seed.Baseline - row.Baseline) / row.Seeds;
        }

        var spans = rows.Select(r => (Left: r.Items.Min(i => i.Left), Right: r.Items.Max(i => i.Right))).ToList();
        var loose = new List<Item>();
        foreach (var item in items.Where(i => !i.Seed))
        {
            var best = -1;
            var bestDistance = double.MaxValue;
            for (var k = 0; k < rows.Count; k++)
            {
                var d = Math.Abs(item.Baseline - rows[k].Baseline);
                if (d > (item.Grown ? 1.5 : 0.75) * body || d >= bestDistance)
                    continue;
                if (item.Left < spans[k].Left - 1.5 * body || item.Left > spans[k].Right + 1.5 * body)
                    continue;
                best = k;
                bestDistance = d;
            }

            if (best >= 0)
                rows[best].Items.Add(item);
            else
                loose.Add(item);
        }

        // Text of other sizes (headings, captions, footnotes) forms rows of its own.
        foreach (var item in loose.OrderByDescending(i => i.Baseline))
        {
            var row = rows.FirstOrDefault(r => r.Seeds == 0 && Math.Abs(r.Baseline - item.Baseline) <= 0.3 * item.Size);
            if (row == null)
            {
                row = new Row { Baseline = item.Baseline };
                rows.Add(row);
            }
            row.Items.Add(item);
        }

        foreach (var row in rows)
            row.Items.Sort((a, b) => a.Left.CompareTo(b.Left));
        return rows.OrderByDescending(r => r.Baseline).ToList();
    }

    private static bool IsBigSymbol(Item i, double body) => i.Text.Length == 1 && "∑∏∫∮⋃⋂".Contains(i.Text[0]) && i.Size > body;

    /// <summary>Index of the first item of a trailing equation number ("(9-3)" at the right margin), or -1.</summary>
    private static int NumberStart(Row row, double body, double xr)
    {
        var items = row.Items;
        if (items.Count < 4 || items[^1].Right < xr - 1.5 * body)
            return -1;
        for (var k = items.Count - 1; k > 0; k--)
        {
            if (items[k].Left - items[k - 1].Right >= 1.5 * body)
            {
                var text = string.Concat(items.Skip(k).Select(i => i.Text));
                return items.Skip(k).All(i => i.IsGlyph) && EquationNumber.IsMatch(text) ? k : -1;
            }
        }
        return -1;
    }

    private static bool IsDisplay(Row row, int number, double body, double xl, double xr, List<PdfHorizontalRule> longRules)
    {
        var main = number >= 0 ? row.Items.Take(number).ToList() : row.Items;
        // Two ordinary words ("…, so the gain is …") make a line of text with a formula in it, not a display.
        if (main.Count == 0 || IsProse(main, body, 2) || InTable(row, longRules, body))
            return false;

        var left = main.Min(i => i.Left);
        var right = main.Max(i => i.Right);
        var indented = left >= xl + 1.0 * body;
        if (!indented)
            return false;
        if (number >= 0)
            return true;
        // A display fraction has numerator and denominator in the text size; \textstyle fractions sit inside text.
        if (main.Any(i => i.Node != null && i.Size >= 0.9 * body))
            return true;

        var width = xr - xl;
        // A long display line can reach the margin (or a little past it, as TeX allows a slightly overfull line).
        var centered = right <= xr + 1.0 * body
            && Math.Abs((left + right) / 2 - (xl + xr) / 2) <= 0.12 * width;
        return centered && right - left >= 0.25 * width && main.Any(i => i.Text == "=");
    }

    /// <summary>An indented row with an equals sign directly under or over a display row (second line of an align).</summary>
    private static bool Continues(Row row, double body, double xl, List<PdfHorizontalRule> longRules) =>
        row.Left >= xl + 3 * body && row.Seeds > 0 && row.Items.Any(i => i.Text == "=")
        && !IsProse(row.Items, body) && !InTable(row, longRules, body);

    /// <summary>Ordinary upright words (three or more by default): a line of text, not an equation.</summary>
    private static bool IsProse(List<Item> items, double body, int minWords = 3)
    {
        var words = 0;
        var sb = new StringBuilder();
        Item? previous = null;

        void Flush()
        {
            var w = sb.ToString();
            if (w.Length >= 3 && w.All(char.IsLower) && !MathWords.Contains(w))
                words++;
            sb.Clear();
        }

        foreach (var i in items)
        {
            var gap = previous != null && i.Left - previous.Right >= 0.15 * body;
            if (!i.IsGlyph || i.Italic || !i.Seed || gap)
                Flush();
            if (i.IsGlyph && !i.Italic && i.Seed && i.Text.Length == 1 && char.IsLetter(i.Text[0]))
                sb.Append(i.Text);
            else
                Flush();
            previous = i;
        }
        Flush();
        return words >= minWords;
    }

    /// <summary>A row with long rules (table borders) both above and below it, close enough to belong to one table.</summary>
    private static bool InTable(Row row, List<PdfHorizontalRule> longRules, double body, double reach = 30)
    {
        var left = row.Left;
        var right = row.Right;
        var above = longRules.Any(r => r.Y > row.Top - 0.1 * body && r.Y < row.Top + reach * body && r.Left < right && r.Right > left);
        var below = longRules.Any(r => r.Y < row.Bottom + 0.1 * body && r.Y > row.Bottom - reach * body && r.Left < right && r.Right > left);
        return above && below;
    }

    // ---- structure --------------------------------------------------------------------------------------------------

    /// <summary>Turns a set of items (one line of math at one script level) into a node sequence.</summary>
    private static MathSeq BuildSeq(List<Item> input)
    {
        var seq = new MathSeq();
        if (input.Count == 0)
            return seq;
        var items = input.OrderBy(i => i.Left).ToList();

        // Base size: the largest glyph size (scripts are smaller), base line: median baseline of those glyphs.
        var glyphItems = items.Where(i => i.IsGlyph && !IsBig(i)).ToList();
        double baseSize;
        double baseline;
        if (glyphItems.Count > 0)
        {
            baseSize = glyphItems.Max(i => Math.Round(i.Size * 2) / 2);
            if (items.Any(i => i.Node != null))
                baseSize = Math.Max(baseSize, items.Where(i => i.Node != null).Max(i => i.Size));
            var onBase = glyphItems.Where(i => Math.Abs(i.Size - baseSize) <= 0.5).Select(i => i.Baseline).ToList();
            baseline = onBase.Count > 0
                ? Median(onBase)
                : Median(items.Where(i => i.Node != null).Select(i => i.Baseline));
        }
        else
        {
            baseSize = items.Max(i => i.Size);
            baseline = Median(items.Select(i => i.Baseline));
        }

        // Script level of every item: 1 superscript, -1 subscript, 0 base.
        var level = new int[items.Count];
        for (var k = 0; k < items.Count; k++)
        {
            var i = items[k];
            if (!i.IsGlyph || IsBig(i))
                continue;
            var offset = i.Baseline - baseline;
            if (i.Size <= 0.85 * baseSize && offset >= 0.12 * baseSize)
                level[k] = 1;
            else if (i.Size <= 0.85 * baseSize && offset <= -0.08 * baseSize)
                level[k] = -1;
        }

        var nodes = new List<(MathNode Node, Item First, Item Last)>();
        var k2 = 0;
        while (k2 < items.Count)
        {
            if (level[k2] != 0)
            {
                // Scripts without a base in front (e.g. a pre-superscript): empty base.
                var (sub, sup, next) = CollectScripts(items, level, k2);
                nodes.Add((new MathScript(new MathSeq(), sub, sup), items[k2], items[next - 1]));
                k2 = next;
                continue;
            }

            var item = items[k2];
            var node = item.Node ?? new MathGlyph(item.Text, item.Italic, item.Bold);
            if (k2 + 1 < items.Count && level[k2 + 1] != 0)
            {
                var (sub, sup, next) = CollectScripts(items, level, k2 + 1);
                var b = new MathSeq();
                var first = item;
                // A number is the base as a whole ("10^{-3}", "2.2608^2"), not only its last digit.
                if (IsNumberGlyph(item))
                {
                    while (nodes.Count > 0 && nodes[^1].Node is MathGlyph && IsNumberGlyph(nodes[^1].Last)
                           && first.Left - nodes[^1].Last.Right < 0.1 * baseSize)
                    {
                        first = nodes[^1].First;
                        b.Items.Insert(0, nodes[^1].Node);
                        nodes.RemoveAt(nodes.Count - 1);
                    }
                }
                b.Items.Add(node);
                nodes.Add((new MathScript(b, sub, sup), first, items[next - 1]));
                k2 = next;
                continue;
            }

            nodes.Add((node, item, item));
            k2++;
        }

        // Gaps: a quad between separate equations ("4.83 V,\quad Gain"), a thin space before a unit or a
        // function name ("4.83\,V", "0.026\ln"). Word spaces binary operators and relations itself, so small gaps
        // next to them are left to Word.
        for (var n = 0; n < nodes.Count; n++)
        {
            if (n > 0)
            {
                var gap = nodes[n].First.Left - nodes[n - 1].Last.Right;
                var spaced = IsSpacedOperator(nodes[n - 1].Last) || IsSpacedOperator(nodes[n].First);
                if (gap >= 0.8 * baseSize)
                    seq.Items.Add(new MathSpace(spaced ? "\u2002" : "\u2003"));
                else if (!spaced && gap >= 0.35 * baseSize)
                    seq.Items.Add(new MathSpace("\u2002"));
                else if (!spaced && gap >= 0.2 * baseSize)
                    seq.Items.Add(new MathSpace("\u2005"));
                else if (!spaced && gap >= ThinGap * baseSize && !IsBracket(nodes[n - 1].Last, nodes[n].First)
                         && !(nodes[n - 1].Last.Italic && nodes[n].First.Italic))
                    seq.Items.Add(new MathSpace("\u2006"));
            }
            seq.Items.Add(nodes[n].Node);
        }

        WrapDelimiters(seq);
        return seq;
    }

    private static bool IsNumberGlyph(Item i) => i.IsGlyph && i.Text.Length == 1 && (char.IsDigit(i.Text[0]) || i.Text[0] == '.');

    private static bool IsBig(Item i) => i.IsGlyph && i.Text.Length == 1 && "∑∏∫∮".Contains(i.Text[0]);

    /// <summary>
    /// Smallest gap (× font size) read as a thin space. LaTeX's \, leaves about 0.11 em between the glyph boxes;
    /// italic letters next to upright ones leave up to about 0.085 em without any space, and the box of an italic
    /// letter or its script can leave even more before the next variable ("β_F R_C"), so no thin space is read
    /// between two italic glyphs.
    /// </summary>
    internal const double ThinGap = 0.095;

    /// <summary>Binary operators and relations: Word's math layout puts the space around these itself.</summary>
    private static bool IsSpacedOperator(Item i) =>
        i.IsGlyph && i.Text.Length == 1 && "=+−-×·<>≈≤≥≠⇒→←⇔∝±∓÷≡∼~".Contains(i.Text[0]);

    private static bool IsBracket(Item left, Item right) =>
        (left.IsGlyph && left.Text.Length == 1 && "([{|/".Contains(left.Text[0]))
        || (right.IsGlyph && right.Text.Length == 1 && ")]}|/,.;:".Contains(right.Text[0]));


    /// <summary>Collects consecutive script items from <paramref name="start"/>: subscript and superscript parts.</summary>
    private static (MathSeq? Sub, MathSeq? Sup, int Next) CollectScripts(List<Item> items, int[] level, int start)
    {
        var sub = new List<Item>();
        var sup = new List<Item>();
        var k = start;
        while (k < items.Count && level[k] != 0)
        {
            // A gap means the next script belongs to something else (two separate scripts in a row are rare).
            if (k > start && items[k].Left - items[k - 1].Right > 0.6 * items[k].Size && level[k] != level[k - 1])
                break;
            (level[k] > 0 ? sup : sub).Add(items[k]);
            k++;
        }

        return (sub.Count > 0 ? BuildSeq(sub) : null, sup.Count > 0 ? BuildSeq(sup) : null, k);
    }

    /// <summary>Brackets around a fraction grow with it: "(", "[" … ")" , "]" on the same level become a delimiter.</summary>
    private static void WrapDelimiters(MathSeq seq)
    {
        var items = seq.Items;
        for (var close = 0; close < items.Count; close++)
        {
            if (items[close] is not MathGlyph c || !IsCloser(c.Text))
                continue;
            var open = -1;
            var depth = 0;
            for (var k = close - 1; k >= 0; k--)
            {
                if (items[k] is MathGlyph g)
                {
                    if (IsCloser(g.Text))
                        depth++;
                    else if (IsOpener(g.Text))
                    {
                        if (depth == 0)
                        {
                            open = k;
                            break;
                        }
                        depth--;
                    }
                }
            }
            if (open < 0 || Opener(c.Text) != ((MathGlyph)items[open]).Text)
                continue;

            var inner = items.GetRange(open + 1, close - open - 1);
            if (!inner.Any(n => n is MathFraction || n is MathRadical || n is MathDelimiter))
                continue;
            var body = new MathSeq();
            body.Items.AddRange(inner);
            var d = new MathDelimiter(((MathGlyph)items[open]).Text, c.Text, body);
            items.RemoveRange(open, close - open + 1);
            items.Insert(open, d);
            close = open;
        }
    }

    private static bool IsOpener(string s) => s is "(" or "[" or "{";

    private static bool IsCloser(string s) => s is ")" or "]" or "}";

    private static string Opener(string close) => close switch
    {
        ")" => "(",
        "]" => "[",
        _ => "{",
    };

    private static double Median(IEnumerable<double> values)
    {
        var list = values.OrderBy(v => v).ToList();
        return list.Count == 0 ? 0 : list[list.Count / 2];
    }

    /// <summary>A readable linear form of a node, for logs and tests: fractions as (a)/(b), scripts as _{} and ^{}.</summary>
    public static string Linear(MathNode node)
    {
        var sb = new StringBuilder();
        Write(node, sb);
        return sb.ToString();
    }

    private static void Write(MathNode node, StringBuilder sb)
    {
        switch (node)
        {
            case MathSeq s:
                foreach (var n in s.Items)
                    Write(n, sb);
                break;
            case MathGlyph g:
                sb.Append(g.Text);
                break;
            case MathSpace:
                sb.Append(' ');
                break;
            case MathFraction f:
                sb.Append("frac{");
                Write(f.Numerator, sb);
                sb.Append("}{");
                Write(f.Denominator, sb);
                sb.Append('}');
                break;
            case MathScript sc:
                Write(sc.Base, sb);
                if (sc.Sub != null)
                {
                    sb.Append("_{");
                    Write(sc.Sub, sb);
                    sb.Append('}');
                }
                if (sc.Sup != null)
                {
                    sb.Append("^{");
                    Write(sc.Sup, sb);
                    sb.Append('}');
                }
                break;
            case MathRadical r:
                sb.Append("sqrt{");
                Write(r.Body, sb);
                sb.Append('}');
                break;
            case MathDelimiter d:
                sb.Append(d.Open).Append("{");
                Write(d.Body, sb);
                sb.Append('}').Append(d.Close);
                break;
        }
    }

    internal static string Describe(MathBlock block) =>
        string.Join(" | ", block.Rows.Select(r => Linear(r.Content) + (r.Number != null ? "  " + r.Number : string.Empty)))
        + string.Create(CultureInfo.InvariantCulture, $" (page {block.Page})");
}
