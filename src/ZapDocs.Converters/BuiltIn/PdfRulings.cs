using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using ZapDocs.Core;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>A straight horizontal or vertical ruling of a page (table border, booktabs rule), PDF coordinates.</summary>
/// <param name="Horizontal">True for a horizontal segment (y constant), false for a vertical one (x constant).</param>
/// <param name="Position">y of a horizontal segment, x of a vertical one.</param>
/// <param name="Start">Smaller end (x for horizontal, y for vertical).</param>
/// <param name="End">Larger end.</param>
internal readonly record struct PdfRuling(bool Horizontal, double Position, double Start, double End)
{
    public double Length => End - Start;

    /// <summary>True when the segment covers <paramref name="value"/> (with a tolerance).</summary>
    public bool Covers(double value, double tolerance) => value >= Start - tolerance && value <= End + tolerance;
}

/// <summary>The bounding box of one vector shape of a page (PDF coordinates).</summary>
/// <param name="HorizontalLine">True for a flat horizontal stroke (a rule or an underline).</param>
internal readonly record struct PdfGraphicBox(double Left, double Bottom, double Right, double Top, bool HorizontalLine);

/// <summary>Reads the horizontal and vertical rulings of a page from its vector paths.</summary>
internal static class PdfRulings
{
    /// <summary>The bounding boxes of the vector shapes of the page (boxes, curves, lines; not page-sized backgrounds).</summary>
    public static List<PdfGraphicBox> ExtractGraphics(Page page)
    {
        var result = new List<PdfGraphicBox>();
        try
        {
            foreach (var path in page.Paths)
            {
                if (!path.IsStroked && !path.IsFilled)
                    continue;
                foreach (var subpath in path)
                {
                    if (subpath.GetBoundingRectangle() is not { } b || double.IsNaN(b.Width) || double.IsNaN(b.Height))
                        continue;
                    if (b.Width < 2 && b.Height < 2)
                        continue;
                    if (b.Width > 0.8 * page.Width && b.Height > 0.8 * page.Height)
                        continue;
                    result.Add(new PdfGraphicBox(b.Left, b.Bottom, b.Right, b.Top, b.Height <= MaxThickness));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Could not read the vector shapes of page {page.Number}: {ex.GetType().Name}: {ex.Message}");
        }

        return result;
    }

    /// <summary>Filled rectangles thinner than this are lines (many producers draw borders as thin boxes).</summary>
    private const double MaxThickness = 2.5;

    /// <summary>Shorter segments (arrow heads, tick marks, glyph-like strokes) are ignored.</summary>
    private const double MinLength = 4;

    /// <summary>Returns the merged rulings of the page; an empty list when the page has no paths or they cannot be read.</summary>
    public static List<PdfRuling> Extract(Page page)
    {
        var raw = new List<PdfRuling>();
        try
        {
            foreach (var path in page.Paths)
            {
                if (!path.IsStroked && !path.IsFilled)
                    continue;

                foreach (var subpath in path)
                    AddSubpath(subpath, path.IsStroked, raw);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Could not read the vector paths of page {page.Number}: {ex.GetType().Name}: {ex.Message}");
            return [];
        }

        return Merge(raw);
    }

    private static void AddSubpath(PdfSubpath subpath, bool stroked, List<PdfRuling> output)
    {
        PdfRectangle? box;
        try
        {
            box = subpath.GetBoundingRectangle();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return;
        }

        if (box is not { } b || double.IsNaN(b.Width) || double.IsNaN(b.Height))
            return;

        var hasCurve = subpath.Commands.Any(c => c is PdfSubpath.BezierCurve);
        if (hasCurve)
            return; // rounded boxes and arrows of diagrams, not table borders

        var w = b.Width;
        var h = b.Height;

        // A thin box or a single line: one ruling.
        if (h <= MaxThickness && w >= MinLength)
        {
            output.Add(new PdfRuling(true, (b.Top + b.Bottom) / 2, b.Left, b.Right));
            return;
        }

        if (w <= MaxThickness && h >= MinLength)
        {
            output.Add(new PdfRuling(false, (b.Left + b.Right) / 2, b.Bottom, b.Top));
            return;
        }

        // A stroked rectangle draws its four edges. Filled larger shapes are backgrounds, not borders.
        if (stroked && subpath.IsDrawnAsRectangle && w >= MinLength && h >= MinLength)
        {
            output.Add(new PdfRuling(true, b.Top, b.Left, b.Right));
            output.Add(new PdfRuling(true, b.Bottom, b.Left, b.Right));
            output.Add(new PdfRuling(false, b.Left, b.Bottom, b.Top));
            output.Add(new PdfRuling(false, b.Right, b.Bottom, b.Top));
            return;
        }

        // A polyline (e.g. the border of a cell drawn as one path): its straight axis-parallel pieces.
        if (stroked)
        {
            PdfPoint? current = null;
            PdfPoint? start = null;
            foreach (var command in subpath.Commands)
            {
                switch (command)
                {
                    case PdfSubpath.Move move:
                        current = move.Location;
                        start = move.Location;
                        break;
                    case PdfSubpath.Line line:
                        AddLine(line.From, line.To, output);
                        current = line.To;
                        break;
                    case PdfSubpath.Close when current is { } c && start is { } s:
                        AddLine(c, s, output);
                        current = s;
                        break;
                }
            }
        }
    }

    private static void AddLine(PdfPoint from, PdfPoint to, List<PdfRuling> output)
    {
        var dx = Math.Abs(to.X - from.X);
        var dy = Math.Abs(to.Y - from.Y);
        if (dy <= 0.5 && dx >= MinLength)
            output.Add(new PdfRuling(true, (from.Y + to.Y) / 2, Math.Min(from.X, to.X), Math.Max(from.X, to.X)));
        else if (dx <= 0.5 && dy >= MinLength)
            output.Add(new PdfRuling(false, (from.X + to.X) / 2, Math.Min(from.Y, to.Y), Math.Max(from.Y, to.Y)));
    }

    /// <summary>Joins collinear segments that overlap or touch (cell borders are often drawn cell by cell).</summary>
    internal static List<PdfRuling> Merge(List<PdfRuling> segments)
    {
        var result = new List<PdfRuling>();
        foreach (var group in segments.GroupBy(s => s.Horizontal))
        {
            var sorted = group.OrderBy(s => s.Position).ThenBy(s => s.Start).ToList();
            var used = new bool[sorted.Count];
            for (var i = 0; i < sorted.Count; i++)
            {
                if (used[i])
                    continue;

                // Collect the segments on (about) the same position, then join their intervals.
                var line = new List<PdfRuling> { sorted[i] };
                used[i] = true;
                for (var j = i + 1; j < sorted.Count && sorted[j].Position - sorted[i].Position <= 1.0; j++)
                {
                    if (used[j])
                        continue;
                    line.Add(sorted[j]);
                    used[j] = true;
                }

                var position = line.Average(s => s.Position);
                PdfRuling? current = null;
                foreach (var s in line.OrderBy(s => s.Start))
                {
                    if (current is { } c && s.Start <= c.End + 1.0)
                    {
                        current = c with { End = Math.Max(c.End, s.End) };
                        continue;
                    }

                    if (current is { } done)
                        result.Add(done);
                    current = new PdfRuling(group.Key, position, s.Start, s.End);
                }

                if (current is { } last)
                    result.Add(last);
            }
        }

        return result;
    }
}
