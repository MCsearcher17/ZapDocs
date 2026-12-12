using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Groups the styled glyphs of one page into visual lines.</summary>
internal static class PdfLineBuilder
{
    /// <summary>How many earlier lines a fragment is compared with when looking for its line.</summary>
    private const int MergeLookBack = 12;

    /// <summary>Builds lines in content order (fragments on one baseline that touch each other are joined).</summary>
    public static List<PdfLine> Build(IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        var lines = Merge(Split(glyphs));
        MarkSiblings(lines);
        return lines;
    }

    /// <summary>Cuts the glyph stream into fragments at line starts, baseline changes and large horizontal jumps.</summary>
    private static List<PdfLine> Split(IReadOnlyList<PdfStyledGlyph> glyphs)
    {
        var result = new List<PdfLine>();
        List<PdfStyledGlyph>? current = null;
        var reference = 0.0;
        var previous = default(PdfStyledGlyph);
        foreach (var glyph in glyphs)
        {
            if (string.IsNullOrWhiteSpace(glyph.Text))
                continue;

            var size = Math.Max(1, glyph.Style.SizePt);
            var split = current is null || glyph.LineStart;
            if (!split)
            {
                var gap = glyph.Left - (previous.Left + previous.Width);
                if (glyph.Script == 0 && Math.Abs(glyph.Baseline - reference) > 0.4 * size)
                    split = true;
                else if (gap > 3 * size || gap < -2 * size)
                    split = true;
            }

            if (split)
            {
                if (current is { Count: > 0 })
                    result.Add(new PdfLine(current));
                current = [glyph with { GapBefore = false }];
                reference = glyph.Baseline;
            }
            else
            {
                current!.Add(glyph);
            }

            previous = glyph;
        }

        if (current is { Count: > 0 })
            result.Add(new PdfLine(current));
        return result;
    }

    private static List<PdfLine> Merge(List<PdfLine> fragments)
    {
        var lines = new List<PdfLine>();
        foreach (var fragment in fragments)
        {
            PdfLine? target = null;
            var prepend = false;
            var gap = 0.0;
            var size = fragment.Size;
            for (int i = lines.Count - 1, seen = 0; i >= 0 && seen < MergeLookBack; i--, seen++)
            {
                var line = lines[i];
                var s = Math.Max(line.Size, fragment.Size);
                if (Math.Abs(line.Baseline - fragment.Baseline) > 0.35 * Math.Min(line.Size, fragment.Size))
                    continue;

                var after = fragment.Left - line.Right;
                var before = line.Left - fragment.Right;
                if (after >= -0.3 * s && after <= 1.2 * s)
                {
                    target = line; gap = after; size = s;
                    break;
                }

                if (before >= -0.3 * s && before <= 1.2 * s)
                {
                    target = line; gap = before; size = s; prepend = true;
                    break;
                }
            }

            if (target is null)
            {
                lines.Add(fragment);
                continue;
            }

            var wide = gap >= 0.15 * size;
            if (!prepend)
            {
                target.Glyphs.Add(fragment.Glyphs[0] with { GapBefore = wide });
                target.Glyphs.AddRange(fragment.Glyphs.Skip(1));
            }
            else
            {
                var oldFirst = target.Glyphs[0];
                target.Glyphs[0] = oldFirst with { GapBefore = wide };
                target.Glyphs.InsertRange(0, fragment.Glyphs);
            }

            target.Recompute();
        }

        return lines;
    }

    private static void MarkSiblings(List<PdfLine> lines)
    {
        var order = lines.OrderByDescending(l => l.Baseline).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            for (var j = i + 1; j < order.Count; j++)
            {
                if (order[i].Baseline - order[j].Baseline > 0.35 * order[i].Size)
                    break;
                order[i].HasSibling = true;
                order[j].HasSibling = true;
            }
        }
    }
}
