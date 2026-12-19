using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>
/// Finds vector diagrams (block diagrams, circuits, charts drawn with lines and curves) and turns their labels into
/// compact rows. Without this every label of a diagram becomes a paragraph of its own, which stretches the diagram
/// to many times its height in Word and pushes the rest of the page onto the next one.
/// </summary>
internal static class PdfFigureDetector
{
    /// <summary>Shapes closer than this belong to the same diagram (points).</summary>
    private const double Join = 12;

    /// <summary>Pages with more shapes than this (maps, plots with thousands of points) are left alone.</summary>
    private const int MaxShapes = 3000;

    public static List<PdfFigureModel> Detect(
        List<PdfLine> lines, List<PdfGraphicBox> graphics, IReadOnlyList<PdfTableModel> tables, PdfTextStyle body,
        HashSet<PdfLine> consumed)
    {
        var figures = new List<PdfFigureModel>();
        var shapes = graphics
            .Where(g => !tables.Any(t => g.Left >= t.Left - 2 && g.Right <= t.Right + 2 && g.Bottom >= t.Bottom - 2 && g.Top <= t.Top + 2))
            .ToList();
        if (shapes.Count < 3 || shapes.Count > MaxShapes)
            return figures;

        // Clusters of shapes that touch or nearly touch.
        var parent = Enumerable.Range(0, shapes.Count).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        for (var i = 0; i < shapes.Count; i++)
        for (var j = i + 1; j < shapes.Count; j++)
        {
            var a = shapes[i];
            var b = shapes[j];
            if (a.Left - Join <= b.Right && b.Left - Join <= a.Right && a.Bottom - Join <= b.Top && b.Bottom - Join <= a.Top)
                parent[Find(i)] = Find(j);
        }

        foreach (var cluster in Enumerable.Range(0, shapes.Count).GroupBy(Find).Select(g => g.Select(i => shapes[i]).ToList()))
        {
            // Underlines and rules alone are not a diagram.
            if (cluster.Count < 3 || cluster.All(s => s.HorizontalLine))
                continue;

            var left = cluster.Min(s => s.Left) - 4;
            var right = cluster.Max(s => s.Right) + 4;
            var bottom = cluster.Min(s => s.Bottom) - 4;
            var top = cluster.Max(s => s.Top) + 4;
            if (right - left < 40 || top - bottom < 30)
                continue;

            var inside = lines
                .Where(l => !consumed.Contains(l) && l.Block is null && l.Glyphs.Count > 0
                            && l.Left >= left - l.Size && l.Right <= right + l.Size
                            && (l.Top + l.Bottom) / 2 > bottom && (l.Top + l.Bottom) / 2 < top)
                .ToList();
            if (inside.Count < 2)
                continue;

            // Labels are short; running text inside a frame is a paragraph, not a diagram.
            var lengths = inside.Select(l => l.Glyphs.Count).OrderBy(n => n).ToList();
            if (lengths[lengths.Count / 2] > 30)
                continue;

            var figure = new PdfFigureModel(left, right, top, bottom);
            foreach (var row in Rows(inside))
            {
                var paragraph = BuildRow(row, body);
                if (paragraph is not null)
                    figure.Paragraphs.Add(paragraph);
            }

            if (figure.Paragraphs.Count == 0)
                continue;
            foreach (var l in inside)
                consumed.Add(l);
            figures.Add(figure);
        }

        return figures;
    }

    private static List<List<PdfLine>> Rows(List<PdfLine> lines)
    {
        var rows = new List<List<PdfLine>>();
        foreach (var line in lines.OrderByDescending(l => l.Baseline))
        {
            if (rows.Count > 0 && Math.Abs(rows[^1][0].Baseline - line.Baseline) <= 0.35 * Math.Min(rows[^1][0].Size, line.Size))
                rows[^1].Add(line);
            else
                rows.Add([line]);
        }

        return rows.Select(r => r.OrderBy(l => l.Left).ToList()).ToList();
    }

    /// <summary>One row of labels: a tab before every label, a left tab stop at its x position.</summary>
    private static PdfParagraphModel? BuildRow(List<PdfLine> row, PdfTextStyle body)
    {
        var runs = new List<PdfRun>();
        var stops = new List<double>();
        foreach (var line in row)
        {
            var output = new List<PdfBlock>();
            PdfParagraphBuilder.BuildInFrame([line], line.Left, line.Right, body, output);
            var pieceRuns = output.OfType<PdfParagraphModel>().SelectMany(p => p.Runs).ToList();
            if (pieceRuns.Count == 0)
                continue;
            runs.Add(pieceRuns[0] with { Text = "\t", Script = 0 });
            runs.AddRange(pieceRuns);
            stops.Add(line.Left);
        }

        if (runs.Count == 0)
            return null;

        var paragraph = new PdfParagraphModel(runs, row.Min(l => l.Left), row.Max(l => l.Right), false, 1, true)
        {
            Top = row.Max(l => l.Top),
            Bottom = row.Min(l => l.Bottom),
            FirstBaseline = row[0].Baseline,
            LastBaseline = row[0].Baseline,
            FirstLineLeft = row.Min(l => l.Left),
            BodyLeft = row.Min(l => l.Left),
        };
        paragraph.TabStops.AddRange(stops);
        return paragraph;
    }
}
