namespace ZapDocs.Converters.BuiltIn;

/// <summary>Recursive XY-cut: splits the lines of a page into text blocks (bands and columns) in reading order.</summary>
internal static class PdfBlockSegmenter
{
    private const int MaxDepth = 24;

    /// <summary>Returns blocks in reading order; every block is sorted top to bottom, then left to right.</summary>
    public static List<List<PdfLine>> Segment(List<PdfLine> lines)
    {
        var result = new List<List<PdfLine>>();
        Cut(lines, result, 0);
        return result;
    }

    private static void Cut(List<PdfLine> lines, List<List<PdfLine>> output, int depth)
    {
        if (lines.Count == 0)
            return;

        if (lines.Count > 1 && depth < MaxDepth)
        {
            var size = MedianSize(lines);
            var bands = SplitHorizontal(lines, 0.45 * size);
            if (bands.Count > 1)
            {
                foreach (var band in bands)
                    Cut(band, output, depth + 1);
                return;
            }

            var columns = SplitVertical(lines, 1.2 * size);
            if (columns.Count > 1)
            {
                foreach (var column in columns)
                    Cut(column, output, depth + 1);
                return;
            }
        }

        output.Add(lines.OrderByDescending(l => l.Baseline).ThenBy(l => l.Left).ToList());
    }

    private static double MedianSize(List<PdfLine> lines)
    {
        // Placeholders (tables, images) have no text size.
        var sizes = lines.Where(l => l.Block is null).Select(l => l.Size).OrderBy(s => s).ToList();
        return sizes.Count == 0 ? 10 : Math.Max(4, sizes[sizes.Count / 2]);
    }

    /// <summary>Splits at vertical gaps of more than <paramref name="gap"/> (top band first).</summary>
    private static List<List<PdfLine>> SplitHorizontal(List<PdfLine> lines, double gap)
    {
        var sorted = lines.OrderByDescending(l => l.Top).ToList();
        var bands = new List<List<PdfLine>> { new() { sorted[0] } };
        var minBottom = sorted[0].Bottom;
        for (var i = 1; i < sorted.Count; i++)
        {
            var line = sorted[i];
            if (minBottom - line.Top > gap)
            {
                bands.Add([]);
                minBottom = line.Bottom;
            }
            else
            {
                minBottom = Math.Min(minBottom, line.Bottom);
            }

            bands[^1].Add(line);
        }

        return bands;
    }

    /// <summary>Splits at horizontal gutters wider than <paramref name="gutter"/> (left column first).</summary>
    private static List<List<PdfLine>> SplitVertical(List<PdfLine> lines, double gutter)
    {
        var sorted = lines.OrderBy(l => l.Left).ToList();
        var columns = new List<List<PdfLine>> { new() { sorted[0] } };
        var maxRight = sorted[0].Right;
        for (var i = 1; i < sorted.Count; i++)
        {
            var line = sorted[i];
            if (line.Left - maxRight > gutter)
            {
                columns.Add([]);
                maxRight = line.Right;
            }
            else
            {
                maxRight = Math.Max(maxRight, line.Right);
            }

            columns[^1].Add(line);
        }

        return columns;
    }
}
