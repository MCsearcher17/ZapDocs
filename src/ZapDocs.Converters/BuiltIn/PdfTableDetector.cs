using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>
/// Finds tables on a page and rebuilds them as a grid of cells. Three kinds are recognised:
/// <list type="number">
/// <item>Ruled grids (Word, LibreOffice, Excel, LaTeX <c>|c|c|</c> with <c>\hline</c>): rows and columns come from
/// the drawn borders, merged cells from missing inner borders.</item>
/// <item>Rule-only tables (LaTeX booktabs, "horizontal lines" table styles): at least two horizontal rules of the
/// same width with tabular text between them; columns come from the empty gutters in the text.</item>
/// <item>Borderless tables: at least three rows and three columns of short texts separated by wide gutters.</item>
/// </list>
/// Lines used by a table are reported so that the paragraph builder leaves them out.
/// </summary>
internal static class PdfTableDetector
{
    private const double Tolerance = 2.0;

    /// <summary>Rules of rule-only tables must be at least this long (points).</summary>
    private const double MinRuleLength = 30;

    /// <summary>One visual row of text: the glyphs of the lines that share a baseline.</summary>
    private sealed class TextRow
    {
        public TextRow(PdfLine first)
        {
            Lines.Add(first);
            Baseline = first.Baseline;
            Size = first.Size;
        }

        public List<PdfLine> Lines { get; } = [];
        public double Baseline { get; }
        public double Size { get; private set; }

        public IEnumerable<PdfStyledGlyph> Glyphs => Lines.SelectMany(l => l.Glyphs);

        public void Add(PdfLine line)
        {
            Lines.Add(line);
            Size = Math.Max(Size, line.Size);
        }
    }

    /// <summary>
    /// Detects the tables of a page. Returns them top to bottom; <paramref name="consumed"/> receives the lines whose
    /// text now lives in a table.
    /// </summary>
    public static List<PdfTableModel> Detect(
        List<PdfLine> lines, List<PdfRuling> rulings, PdfTextStyle body, out HashSet<PdfLine> consumed)
    {
        consumed = [];
        var tables = new List<PdfTableModel>();
        if (lines.Count == 0)
            return tables;

        var usedRulings = new HashSet<PdfRuling>();
        foreach (var table in DetectGrids(lines, rulings, body, consumed, usedRulings))
            tables.Add(table);

        var free = rulings.Where(r => !usedRulings.Contains(r)).ToList();
        foreach (var table in DetectRuleTables(lines, free, body, consumed))
            tables.Add(table);

        foreach (var table in DetectBorderless(lines, body, consumed))
            tables.Add(table);

        return tables.OrderByDescending(t => t.Top).ToList();
    }

    // ---------------------------------------------------------------- ruled grids

    private static IEnumerable<PdfTableModel> DetectGrids(
        List<PdfLine> lines, List<PdfRuling> rulings, PdfTextStyle body, HashSet<PdfLine> consumed, HashSet<PdfRuling> usedRulings)
    {
        var segments = rulings.Where(r => r.Length >= 4).ToList();
        var horizontals = segments.Where(s => s.Horizontal).ToList();
        var verticals = segments.Where(s => !s.Horizontal).ToList();
        if (horizontals.Count < 2 || verticals.Count < 1)
            yield break;

        // Connected components of touching horizontal and vertical segments.
        var all = horizontals.Concat(verticals).ToList();
        var parent = Enumerable.Range(0, all.Count).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        for (var i = 0; i < horizontals.Count; i++)
        {
            for (var j = 0; j < verticals.Count; j++)
            {
                var h = horizontals[i];
                var v = verticals[j];
                if (h.Covers(v.Position, Tolerance) && v.Covers(h.Position, Tolerance))
                    parent[Find(i)] = Find(horizontals.Count + j);
            }
        }

        var components = Enumerable.Range(0, all.Count).GroupBy(Find).Select(g => g.Select(i => all[i]).ToList());
        foreach (var component in components)
        {
            var hs = component.Where(s => s.Horizontal).ToList();
            var vs = component.Where(s => !s.Horizontal).ToList();
            if (hs.Count < 2 || vs.Count < 1)
                continue;

            var left = hs.Min(h => h.Start);
            var right = hs.Max(h => h.End);
            var top = vs.Max(v => v.End);
            var bottom = vs.Min(v => v.Start);
            top = Math.Max(top, hs.Max(h => h.Position));
            bottom = Math.Min(bottom, hs.Min(h => h.Position));

            var xs = Cluster(vs.Select(v => v.Position).Append(left).Append(right), Tolerance).OrderBy(x => x).ToList();
            var ys = Cluster(hs.Select(h => h.Position).Append(top).Append(bottom), Tolerance).OrderByDescending(y => y).ToList();
            var columns = xs.Count - 1;
            var rows = ys.Count - 1;
            if (columns < 1 || rows < 1 || columns * rows < 2 || columns > 40 || rows > 400)
                continue;
            if (xs.Zip(xs.Skip(1), (a, b) => b - a).Any(w => w < 3) || ys.Zip(ys.Skip(1), (a, b) => a - b).Any(h => h < 3))
                continue;

            // Most lattice edges must be drawn; diagrams of boxes and arrows leave most of them empty.
            bool HEdge(int k, int c) => hs.Any(h => Math.Abs(h.Position - ys[k]) <= Tolerance && h.Covers((xs[c] + xs[c + 1]) / 2, 0));
            bool VEdge(int k, int r) => vs.Any(v => Math.Abs(v.Position - xs[k]) <= Tolerance && v.Covers((ys[r] + ys[r + 1]) / 2, 0));
            var present = 0;
            var total = 0;
            for (var k = 0; k <= rows; k++)
            for (var c = 0; c < columns; c++)
            {
                total++;
                if (HEdge(k, c)) present++;
            }

            for (var k = 0; k <= columns; k++)
            for (var r = 0; r < rows; r++)
            {
                total++;
                if (VEdge(k, r)) present++;
            }

            if (present < 0.7 * total)
                continue;

            // A table has its top and bottom border over (almost) every column; boxes joined by arrows do not.
            var topCovered = Enumerable.Range(0, columns).Count(c => HEdge(0, c));
            var bottomCovered = Enumerable.Range(0, columns).Count(c => HEdge(rows, c));
            if (topCovered < 0.9 * columns || bottomCovered < 0.9 * columns)
                continue;

            var inside = lines.Where(l => !consumed.Contains(l) && Inside(l, left, right, top, bottom)).ToList();
            if (inside.Count == 0)
                continue;

            // Cells: a missing inner vertical border joins two cells of a row, a missing inner horizontal border
            // joins a cell with the one below.
            var table = new PdfTableModel(left, right, top, bottom, xs) { Grid = true };
            var owner = new PdfTableCell?[rows, columns];
            for (var r = 0; r < rows; r++)
            {
                var row = new List<PdfTableCell>();
                var c = 0;
                while (c < columns)
                {
                    var span = 1;
                    while (c + span < columns && !VEdge(c + span, r))
                        span++;

                    var cell = new PdfTableCell(c, span);
                    if (r > 0 && owner[r - 1, c] is { } above && above.Column == c && above.ColumnSpan == span
                        && Enumerable.Range(c, span).All(k => !HEdge(r, k)))
                    {
                        cell.VerticalMerge = PdfVerticalMerge.Continue;
                        if (above.VerticalMerge == PdfVerticalMerge.None)
                            above.VerticalMerge = PdfVerticalMerge.Restart;
                    }

                    for (var k = c; k < c + span; k++)
                        owner[r, k] = cell.VerticalMerge == PdfVerticalMerge.Continue ? owner[r - 1, k] ?? cell : cell;
                    row.Add(cell);
                    c += span;
                }

                table.Rows.Add(row);
            }

            // Text of every glyph goes to the cell that covers its centre (the top cell of a vertical merge).
            var cellGlyphs = new Dictionary<PdfTableCell, List<(PdfLine Line, PdfStyledGlyph Glyph)>>();
            foreach (var line in inside)
            {
                foreach (var g in line.Glyphs)
                {
                    var c = IndexOf(xs, g.Left + g.Width / 2);
                    var r = IndexOfDescending(ys, g.Baseline + 0.3 * g.Style.SizePt);
                    if (c < 0 || r < 0 || owner[r, c] is not { } cell)
                        continue;
                    if (!cellGlyphs.TryGetValue(cell, out var list))
                        cellGlyphs[cell] = list = [];
                    list.Add((line, g));
                }
            }

            FillCells(table, cellGlyphs, body);
            AlignColumns(table, cellGlyphs);
            table.CellPadding = MeasurePadding(table, cellGlyphs);
            foreach (var line in inside)
                consumed.Add(line);
            foreach (var s in component)
                usedRulings.Add(s);
            yield return table;
        }
    }

    // ---------------------------------------------------------------- rule-only tables (booktabs)

    private static IEnumerable<PdfTableModel> DetectRuleTables(
        List<PdfLine> lines, List<PdfRuling> rulings, PdfTextStyle body, HashSet<PdfLine> consumed)
    {
        var rules = rulings.Where(r => r.Horizontal && r.Length >= MinRuleLength).OrderByDescending(r => r.Position).ToList();
        var groups = new List<List<PdfRuling>>();
        foreach (var rule in rules)
        {
            var group = groups.FirstOrDefault(g => Math.Abs(g[0].Start - rule.Start) <= 3 && Math.Abs(g[0].End - rule.End) <= 3);
            if (group is null)
                groups.Add([rule]);
            else
                group.Add(rule);
        }

        foreach (var group in groups.Where(g => g.Count >= 2))
        {
            var left = group.Min(r => r.Start);
            var right = group.Max(r => r.End);

            // Bands between consecutive rules; consecutive tabular bands form one table.
            var run = new List<(double Top, double Bottom, List<PdfLine> Lines)>();
            for (var i = 0; i + 1 <= group.Count; i++)
            {
                var band = i + 1 < group.Count ? BandLines(lines, consumed, group[i].Position, group[i + 1].Position, left, right) : null;
                var tabular = band is not null && IsTabularBand(band.Value.Lines, band.Value.Outside, left, right);
                if (tabular)
                {
                    run.Add((group[i].Position, group[i + 1].Position, band!.Value.Lines));
                    continue;
                }

                if (run.Count > 0)
                {
                    var table = BuildRuleTable(run, left, right, body);
                    if (table is not null)
                    {
                        foreach (var l in run.SelectMany(b => b.Lines))
                            consumed.Add(l);
                        yield return table;
                    }

                    run.Clear();
                }
            }
        }
    }

    private static (List<PdfLine> Lines, bool Outside)? BandLines(
        List<PdfLine> lines, HashSet<PdfLine> consumed, double top, double bottom, double left, double right)
    {
        var result = new List<PdfLine>();
        var outside = false;
        foreach (var line in lines)
        {
            if (consumed.Contains(line) || line.Block is not null)
                continue;
            var mid = (line.Top + line.Bottom) / 2;
            if (mid >= top || mid <= bottom)
                continue;
            if (line.Right <= left || line.Left >= right)
                continue; // beside the table (another column)
            if (line.Left < left - line.Size || line.Right > right + line.Size)
                outside = true;
            result.Add(line);
        }

        return result.Count == 0 ? null : (result, outside);
    }

    private static bool IsTabularBand(List<PdfLine> lines, bool outside, double left, double right)
    {
        if (outside || lines.Count == 0)
            return false;
        var rows = TextRows(lines);
        var size = Median(rows.Select(r => r.Size));
        return Gutters(rows, left, right, MinGutter(size)).Count >= 1;
    }

    private static PdfTableModel? BuildRuleTable(
        List<(double Top, double Bottom, List<PdfLine> Lines)> bands, double left, double right, PdfTextStyle body)
    {
        var allLines = bands.SelectMany(b => b.Lines).ToList();
        var allRows = TextRows(allLines);
        var size = Median(allRows.Select(r => r.Size));
        var gutters = Gutters(allRows, left, right, MinGutter(size));
        if (gutters.Count < 1)
            return null;

        var edges = ColumnEdges(allRows, left, right, gutters);
        var table = new PdfTableModel(left, right, bands[0].Top, bands[^1].Bottom, edges) { CellPadding = TextTablePadding };

        var rowGroups = new List<List<TextRow>>();
        foreach (var band in bands)
        {
            table.RuleAboveRows.Add(rowGroups.Count);
            rowGroups.AddRange(MergeContinuationRows(TextRows(band.Lines), edges));
        }

        table.RuleBelowLastRow = true;
        if (rowGroups.Count < 2 && table.ColumnCount < 2)
            return null;

        FillTextTable(table, rowGroups, body);
        return table;
    }

    // ---------------------------------------------------------------- borderless tables

    private static IEnumerable<PdfTableModel> DetectBorderless(List<PdfLine> lines, PdfTextStyle body, HashSet<PdfLine> consumed)
    {
        var free = lines.Where(l => !consumed.Contains(l) && l.Block is null).ToList();
        if (free.Count < 6)
            yield break;

        var rows = TextRows(free);

        // Rows split into at least two pieces by a wide gap are candidates; runs of close candidate rows are tables.
        var i = 0;
        while (i < rows.Count)
        {
            var size = rows[i].Size;
            if (Pieces(rows[i], 1.5 * size).Count < 2)
            {
                i++;
                continue;
            }

            var j = i + 1;
            while (j < rows.Count
                   && rows[j - 1].Baseline - rows[j].Baseline <= 2.6 * Math.Max(rows[j].Size, rows[j - 1].Size)
                   && Math.Abs(rows[j].Size - size) <= 1.5
                   && Pieces(rows[j], 1.5 * size).Count >= 1)
                j++;

            // Trailing single-piece rows belong to the text after the table.
            while (j > i && Pieces(rows[j - 1], 1.5 * size).Count < 2)
                j--;

            var run = rows.GetRange(i, j - i);
            var table = run.Count >= 3 ? BuildBorderless(run, body) : null;
            if (table is not null)
            {
                foreach (var l in run.SelectMany(r => r.Lines))
                    consumed.Add(l);
                yield return table;
                i = j;
            }
            else
            {
                i++;
            }
        }
    }

    private static PdfTableModel? BuildBorderless(List<TextRow> run, PdfTextStyle body)
    {
        var size = Median(run.Select(r => r.Size));
        var glyphs = run.SelectMany(r => r.Glyphs).ToList();
        var left = glyphs.Min(g => g.Left);
        var right = glyphs.Max(g => g.Left + g.Width);
        var gutters = Gutters(run, left, right, 1.5 * size);
        if (gutters.Count < 2)
            return null;

        var edges = ColumnEdges(run, left - TextTablePadding, right + TextTablePadding, gutters);

        // Most rows must use several columns, and the cells must be short: running text in page columns is not a table.
        var multi = run.Count(r => ColumnsUsed(r, edges) >= 2);
        if (multi < 0.6 * run.Count)
            return null;
        var pieces = run.SelectMany(r => Pieces(r, 1.5 * size)).Select(p => p.Count).OrderBy(n => n).ToList();
        if (pieces[pieces.Count / 2] > 30)
            return null;

        var table = new PdfTableModel(edges[0], edges[^1], run[0].Lines.Max(l => l.Top), run[^1].Lines.Min(l => l.Bottom), edges)
        {
            CellPadding = TextTablePadding,
        };
        FillTextTable(table, run.Select(r => new List<TextRow> { r }).ToList(), body);
        return table;
    }

    // ---------------------------------------------------------------- shared helpers

    /// <summary>Cell margin of rule-only and borderless tables, whose column edges are placed just before the text.</summary>
    private const double TextTablePadding = 2;

    /// <summary>
    /// Column edges of a table without vertical borders: each column starts <see cref="TextTablePadding"/> before
    /// its left-most text, so a column keeps the whole gutter on its right and Word does not wrap its text.
    /// </summary>
    private static List<double> ColumnEdges(List<TextRow> rows, double left, double right, List<double> gutters)
    {
        var edges = new List<double> { left };
        var glyphs = rows.SelectMany(r => r.Glyphs).ToList();
        foreach (var gutter in gutters)
        {
            var start = glyphs.Where(g => g.Left >= gutter).Select(g => g.Left).DefaultIfEmpty(gutter).Min();
            edges.Add(Math.Max(gutter, start - TextTablePadding));
        }

        edges.Add(right);
        return edges;
    }

    /// <summary>The smallest distance between a column's left border and its left-aligned text, as the cell margin.</summary>
    private static double MeasurePadding(
        PdfTableModel table, Dictionary<PdfTableCell, List<(PdfLine Line, PdfStyledGlyph Glyph)>> cellGlyphs)
    {
        var gaps = new List<double>();
        foreach (var (cell, items) in cellGlyphs)
        {
            if (items.Count == 0 || cell.Paragraphs.Any(p => p.Alignment != PdfAlignment.Left))
                continue;
            gaps.Add(items.Min(i => i.Glyph.Left) - table.ColumnEdges[cell.Column]);
        }

        if (gaps.Count == 0)
            return 5.4;
        return Math.Clamp(gaps.Min() - 0.5, 1, 5.4);
    }

    /// <summary>Groups lines into rows by baseline, top to bottom.</summary>
    private static List<TextRow> TextRows(List<PdfLine> lines)
    {
        var rows = new List<TextRow>();
        foreach (var line in lines.Where(l => l.Glyphs.Count > 0).OrderByDescending(l => l.Baseline))
        {
            var row = rows.Count > 0 && Math.Abs(rows[^1].Baseline - line.Baseline) <= 0.35 * Math.Min(rows[^1].Size, line.Size)
                ? rows[^1]
                : null;
            if (row is null)
                rows.Add(new TextRow(line));
            else
                row.Add(line);
        }

        return rows;
    }

    private static double MinGutter(double size) => Math.Max(6, 0.8 * size);

    /// <summary>
    /// x positions (middle of the gap) of the vertical gutters that no glyph of any row crosses, at least
    /// <paramref name="minWidth"/> wide, strictly between <paramref name="left"/> and <paramref name="right"/>.
    /// </summary>
    private static List<double> Gutters(List<TextRow> rows, double left, double right, double minWidth)
    {
        var intervals = rows.SelectMany(r => r.Glyphs)
            .Select(g => (Start: g.Left, End: g.Left + Math.Max(0.1, g.Width)))
            .OrderBy(i => i.Start)
            .ToList();
        var result = new List<double>();
        if (intervals.Count == 0)
            return result;

        var end = intervals[0].End;
        foreach (var (start, stop) in intervals.Skip(1))
        {
            if (start - end >= minWidth && end > left && start < right)
                result.Add((start + end) / 2);
            end = Math.Max(end, stop);
        }

        return result;
    }

    /// <summary>The glyph runs of a row separated by gaps of at least <paramref name="gap"/>, left to right.</summary>
    private static List<List<PdfStyledGlyph>> Pieces(TextRow row, double gap)
    {
        var glyphs = row.Glyphs.OrderBy(g => g.Left).ToList();
        var pieces = new List<List<PdfStyledGlyph>>();
        var end = double.MinValue;
        foreach (var g in glyphs)
        {
            if (pieces.Count == 0 || g.Left - end >= gap)
                pieces.Add([]);
            pieces[^1].Add(g);
            end = Math.Max(end, g.Left + g.Width);
        }

        return pieces;
    }

    private static int ColumnsUsed(TextRow row, List<double> edges) =>
        row.Glyphs.Select(g => IndexOf(edges, g.Left + g.Width / 2)).Where(c => c >= 0).Distinct().Count();

    /// <summary>
    /// A text row whose first column is empty continues the row above (a cell that wraps onto more lines, or a
    /// value centred between the lines of its neighbour).
    /// </summary>
    private static List<List<TextRow>> MergeContinuationRows(List<TextRow> rows, List<double> edges)
    {
        var result = new List<List<TextRow>>();
        foreach (var row in rows)
        {
            var firstColumnUsed = row.Glyphs.Any(g => IndexOf(edges, g.Left + g.Width / 2) == 0);
            if (result.Count > 0 && !firstColumnUsed)
                result[^1].Add(row);
            else
                result.Add([row]);
        }

        return result;
    }

    private static void FillTextTable(PdfTableModel table, List<List<TextRow>> rowGroups, PdfTextStyle body)
    {
        var columns = table.ColumnCount;
        var cellGlyphs = new Dictionary<PdfTableCell, List<(PdfLine Line, PdfStyledGlyph Glyph)>>();
        foreach (var group in rowGroups)
        {
            var row = new List<PdfTableCell>();
            for (var c = 0; c < columns; c++)
                row.Add(new PdfTableCell(c, 1));
            table.Rows.Add(row);

            foreach (var line in group.SelectMany(r => r.Lines))
            {
                foreach (var g in line.Glyphs)
                {
                    var c = Math.Clamp(IndexOf(table.ColumnEdges, g.Left + g.Width / 2), 0, columns - 1);
                    var cell = row[c];
                    if (!cellGlyphs.TryGetValue(cell, out var list))
                        cellGlyphs[cell] = list = [];
                    list.Add((line, g));
                }
            }
        }

        FillCells(table, cellGlyphs, body);
        AlignColumns(table, cellGlyphs);
    }

    /// <summary>Builds the paragraphs of every cell from its glyphs, keeping the original line structure.</summary>
    private static void FillCells(
        PdfTableModel table, Dictionary<PdfTableCell, List<(PdfLine Line, PdfStyledGlyph Glyph)>> cellGlyphs, PdfTextStyle body)
    {
        foreach (var (cell, items) in cellGlyphs)
        {
            var cellLines = new List<PdfLine>();
            foreach (var group in items.GroupBy(i => i.Line))
            {
                var glyphs = group.Select(i => i.Glyph).ToList();
                glyphs[0] = glyphs[0] with { GapBefore = false };
                cellLines.Add(new PdfLine(glyphs));
            }

            var ordered = cellLines.OrderByDescending(l => l.Baseline).ThenBy(l => l.Left).ToList();
            var left = table.ColumnEdges[cell.Column];
            var right = table.ColumnEdges[cell.Column + cell.ColumnSpan];
            var output = new List<PdfBlock>();
            PdfParagraphBuilder.BuildInFrame(ordered, left, right, body, output);
            cell.Paragraphs.AddRange(output.OfType<PdfParagraphModel>());
        }
    }

    /// <summary>
    /// Sets the alignment of the cells of each column: right when the right edges line up and the left ones do not
    /// (numbers), centred when only the centres line up, left otherwise.
    /// </summary>
    private static void AlignColumns(
        PdfTableModel table, Dictionary<PdfTableCell, List<(PdfLine Line, PdfStyledGlyph Glyph)>> cellGlyphs)
    {
        for (var c = 0; c < table.ColumnCount; c++)
        {
            var boxes = new List<(PdfTableCell Cell, double Left, double Right)>();
            foreach (var row in table.Rows)
            {
                var cell = row.FirstOrDefault(x => x.Column == c && x.ColumnSpan == 1);
                if (cell is null || !cellGlyphs.TryGetValue(cell, out var items) || items.Count == 0)
                    continue;
                boxes.Add((cell, items.Min(i => i.Glyph.Left), items.Max(i => i.Glyph.Left + i.Glyph.Width)));
            }

            if (boxes.Count < 2)
                continue;

            var size = Median(boxes.SelectMany(b => b.Cell.Paragraphs).Select(p => p.Size).DefaultIfEmpty(10));
            var spreadLeft = boxes.Max(b => b.Left) - boxes.Min(b => b.Left);
            var spreadRight = boxes.Max(b => b.Right) - boxes.Min(b => b.Right);
            var spreadCentre = boxes.Max(b => (b.Left + b.Right) / 2) - boxes.Min(b => (b.Left + b.Right) / 2);
            var tolerance = Math.Max(1.5, 0.2 * size);
            var alignment = PdfAlignment.Left;
            if (spreadLeft <= tolerance)
                alignment = PdfAlignment.Left;
            else if (spreadRight <= tolerance)
                alignment = PdfAlignment.Right;
            else if (spreadCentre <= tolerance)
                alignment = PdfAlignment.Center;
            else
            {
                // Mostly aligned, with a header that differs: judge by the body rows.
                var bodyBoxes = boxes.Skip(1).ToList();
                if (bodyBoxes.Count >= 2)
                {
                    if (bodyBoxes.Max(b => b.Right) - bodyBoxes.Min(b => b.Right) <= tolerance
                        && bodyBoxes.Max(b => b.Left) - bodyBoxes.Min(b => b.Left) > tolerance)
                        alignment = PdfAlignment.Right;
                    else if (bodyBoxes.Max(b => (b.Left + b.Right) / 2) - bodyBoxes.Min(b => (b.Left + b.Right) / 2) <= tolerance
                             && bodyBoxes.Max(b => b.Left) - bodyBoxes.Min(b => b.Left) > tolerance)
                        alignment = PdfAlignment.Center;
                }
            }

            foreach (var (cell, _, _) in boxes)
            foreach (var p in cell.Paragraphs)
                p.Alignment = alignment;
        }
    }

    private static bool Inside(PdfLine line, double left, double right, double top, double bottom)
    {
        var midY = (line.Top + line.Bottom) / 2;
        var midX = (line.Left + line.Right) / 2;
        return line.Block is null && midY < top && midY > bottom && midX > left && midX < right;
    }

    /// <summary>Index i with edges[i] ≤ x &lt; edges[i+1] (edges ascending), or -1.</summary>
    private static int IndexOf(List<double> edges, double x)
    {
        for (var i = 0; i + 1 < edges.Count; i++)
        {
            if (x >= edges[i] && x < edges[i + 1])
                return i;
        }

        return -1;
    }

    /// <summary>Index i with edges[i] ≥ y &gt; edges[i+1] (edges descending), or -1.</summary>
    private static int IndexOfDescending(List<double> edges, double y)
    {
        for (var i = 0; i + 1 < edges.Count; i++)
        {
            if (y <= edges[i] && y > edges[i + 1])
                return i;
        }

        return -1;
    }

    private static List<double> Cluster(IEnumerable<double> values, double tolerance)
    {
        var result = new List<double>();
        var group = new List<double>();
        foreach (var v in values.OrderBy(v => v))
        {
            if (group.Count > 0 && v - group[^1] > tolerance)
            {
                result.Add(group.Average());
                group.Clear();
            }

            group.Add(v);
        }

        if (group.Count > 0)
            result.Add(group.Average());
        return result;
    }

    private static double Median(IEnumerable<double> values)
    {
        var list = values.OrderBy(v => v).ToList();
        return list.Count == 0 ? 10 : Math.Max(4, list[list.Count / 2]);
    }
}
