using System.Text;
using System.Text.RegularExpressions;
using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Turns the lines of a text block into paragraphs: splitting, de-hyphenation, spaces, styled runs.</summary>
internal static class PdfParagraphBuilder
{
    /// <summary>Bullet characters, "-", "*", private-use symbol glyphs, or "1." / "1)" at the start of a line.</summary>
    private static readonly Regex ListMarker = new(
        @"^(?:[•●▪■◦○·‣⁃–—\-*\p{Co}](?:\s|$)|\d{1,3}[.)]\s)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Horizontal page margin assumed for the "centred" test (points); matches the DOCX margin.</summary>
    public const double MarginPoints = 54;

    /// <summary>
    /// Bullets that Symbol, Wingdings and OpenSymbol draw from the private use area (Word and LibreOffice lists).
    /// Other fonts have no glyph there, so they become the Unicode bullet in the body font.
    /// </summary>
    private static readonly Dictionary<char, string> SymbolBullets = new()
    {
        ['\uF0B7'] = "•", ['\uF0A7'] = "▪", ['\uF0D8'] = "➢", ['\uF076'] = "❖", ['\uF0FC'] = "✓",
        ['\uF0A8'] = "□", ['\uF06E'] = "■", ['\uF06F'] = "□", ['\uF071'] = "❑", ['\uF0E0'] = "➔",
        ['\uF0F0'] = "⇨", ['\uF0B2'] = "◊", ['\uF0BE'] = "—",
    };

    /// <summary>One character of a paragraph under construction.</summary>
    private readonly record struct Item(string Text, PdfTextStyle Style, int Script);

    /// <summary>
    /// Splits a block (top-to-bottom lines) into paragraphs and appends them to <paramref name="output"/>. Placeholder
    /// lines (tables, images) are passed through in their place.
    /// </summary>
    public static void Build(List<PdfLine> block, double pageWidth, PdfTextStyle body, List<PdfBlock> output) =>
        Build(block, new Frame(pageWidth / 2, 0.05 * pageWidth, Math.Max(1, pageWidth - 2 * MarginPoints), true), body, output);

    /// <summary>Builds the paragraphs of a table cell between <paramref name="left"/> and <paramref name="right"/> (alignment left to the caller).</summary>
    public static void BuildInFrame(List<PdfLine> block, double left, double right, PdfTextStyle body, List<PdfBlock> output) =>
        Build(block, new Frame((left + right) / 2, 0, Math.Max(1, right - left), false), body, output);

    /// <summary>Where centred text is measured: the centre x, its tolerance and the usable text width.</summary>
    private readonly record struct Frame(double Centre, double Tolerance, double TextWidth, bool DetectAlignment);

    private static void Build(List<PdfLine> block, Frame frame, PdfTextStyle body, List<PdfBlock> output)
    {
        var first = true;
        var text = new List<PdfLine>();
        foreach (var line in block)
        {
            if (line.Block is null)
            {
                text.Add(line);
                continue;
            }

            first &= !BuildText(text, frame, body, output, first);
            text.Clear();
            output.Add(line.Block);
        }

        BuildText(text, frame, body, output, first);
    }

    /// <summary>Returns true when at least one paragraph was written.</summary>
    private static bool BuildText(List<PdfLine> block, Frame frame, PdfTextStyle body, List<PdfBlock> output, bool startsBlock)
    {
        if (block.Count == 0)
            return false;

        var blockLeft = block.Min(l => l.Left);
        var blockRight = block.Max(l => l.Right);

        // Justified text: most lines end at the right edge, so a line that ends even a little earlier ends its paragraph.
        var flush = block.Count(l => l.Right >= blockRight - Math.Max(1, 0.15 * l.Size));
        var justified = block.Count >= 3 && flush >= 0.6 * (block.Count - 1);

        // The justified edge: the median right edge of the upper half (lines with protruding punctuation or hyphens
        // reach a little further than the others).
        var rights = block.Select(l => l.Right).OrderByDescending(r => r).ToList();
        var edge = justified ? rights[rights.Count / 4] : blockRight;

        var groups = new List<List<PdfLine>>();
        for (var i = 0; i < block.Count; i++)
        {
            var line = block[i];
            var previous = i > 0 ? block[i - 1] : null;
            var next = i + 1 < block.Count ? block[i + 1] : null;
            if (previous is null || StartsParagraph(previous, line, next, blockLeft, blockRight, frame, body,
                    groups[^1].Count > 0 && IsList(groups[^1][0]), justified ? edge : null))
                groups.Add([]);
            groups[^1].Add(line);
        }

        var written = false;
        foreach (var group in groups)
        {
            var paragraph = BuildParagraph(group, frame, body, startsBlock && !written);
            if (paragraph is not null)
            {
                output.Add(paragraph);
                written = true;
            }
        }

        return written;
    }

    private static bool IsList(PdfLine line) => ListMarker.IsMatch(line.StartText(8));

    private static bool StartsParagraph(
        PdfLine prev, PdfLine line, PdfLine? next, double blockLeft, double blockRight, Frame frame, PdfTextStyle body,
        bool prevIsList, double? justifiedEdge)
    {
        if (IsList(line))
            return true;
        if (Math.Abs(line.Size - prev.Size) >= 0.75)
            return true;
        if (line.IsBold != prev.IsBold)
            return true;

        var size = line.Size;
        var indent = line.Left - blockLeft;
        var prevIndent = prev.Left - blockLeft;
        var width = blockRight - blockLeft;
        // In justified text every line but the last of a paragraph ends at the justified edge.
        var prevShort = width > 12 * size
                        && (justifiedEdge is { } edge
                            ? prev.Right < edge - Math.Max(2, 0.3 * size)
                            : prev.Right < blockRight - 4 * size);

        if (!prevIsList && indent >= 0.9 * size && prevIndent < 0.9 * size)
        {
            // An indented line after a full line is either the first line of a new paragraph (first-line indent)
            // or the continuation of a hanging indent ("S1. Input: ..." with the text indented under the label).
            // It is a continuation when the next line keeps the indent, or when this line ends the paragraph.
            var lineShort = width > 12 * size && line.Right < blockRight - 4 * size;
            var centred = Math.Abs((prev.Left + prev.Right) / 2 - (line.Left + line.Right) / 2) <= Math.Max(2, 0.3 * size);
            var hanging = !prevShort && !centred
                          && (next is null
                              || Math.Abs(next.Left - line.Left) <= 0.5 * size
                              || (lineShort && next.Left - blockLeft < 0.9 * size));
            if (!hanging)
                return true;
            return false;
        }

        // The previous line ends early: it was the last line of its paragraph, unless both lines are centred
        // headline lines that wrap together.
        if (prevShort)
        {
            var sameCentre = Math.Abs((prev.Left + prev.Right) / 2 - (line.Left + line.Right) / 2) <= (frame.Tolerance > 0 ? 0.4 * frame.Tolerance : Math.Max(0.02 * frame.TextWidth, 2));
            var headline = prev.Size >= 1.2 * Math.Max(1, body.SizePt);
            if (!(sameCentre && headline))
                return true;
        }

        return false;
    }

    private static PdfParagraphModel? BuildParagraph(List<PdfLine> lines, Frame frame, PdfTextStyle body, bool startsBlock)
    {
        var items = new List<Item>();
        double left = double.MaxValue, right = double.MinValue;
        var sibling = false;

        for (var li = 0; li < lines.Count; li++)
        {
            var line = lines[li];
            left = Math.Min(left, line.Left);
            right = Math.Max(right, line.Right);
            sibling |= line.HasSibling;

            for (var gi = 0; gi < line.Glyphs.Count; gi++)
            {
                var glyph = line.Glyphs[gi];
                if (gi == 0 && li > 0 && items.Count > 0)
                {
                    if (EndsWithHyphen(items) && glyph.Text.Length > 0 && char.IsLower(glyph.Text[0]))
                        items.RemoveAt(items.Count - 1);
                    else
                        AddSpace(items, glyph);
                }
                else if (gi > 0 && glyph.GapBefore && !(glyph.Script != 0 && line.Glyphs[gi - 1].Script == 0))
                {
                    AddSpace(items, glyph);
                }

                items.Add(new Item(glyph.Text, glyph.Style, glyph.Script));
            }
        }

        var runs = BuildRuns(items, body);
        if (runs.Count == 0)
            return null;

        var paragraph = new PdfParagraphModel(runs, left, right, IsList(lines[0]), lines.Count, sibling)
        {
            Top = lines.Max(l => l.Top),
            Bottom = lines.Min(l => l.Bottom),
            FirstBaseline = lines[0].Baseline,
            LastBaseline = lines[^1].Baseline,
            FirstLineLeft = lines[0].Left,
            BodyLeft = lines.Count > 1 ? lines.Skip(1).Min(l => l.Left) : lines[0].Left,
            StartsBlock = startsBlock,
        };
        var centre = (left + right) / 2;
        if (frame.DetectAlignment && Math.Abs(centre - frame.Centre) <= frame.Tolerance && right - left < 0.7 * frame.TextWidth)
            paragraph.Alignment = PdfAlignment.Center;
        return paragraph;
    }

    /// <summary>Joins two parts of one paragraph (split by a column break): de-hyphenates or adds a space.</summary>
    public static PdfParagraphModel Join(PdfParagraphModel a, PdfParagraphModel b)
    {
        var runs = new List<PdfRun>(a.Runs);
        var last = runs[^1];
        var text = last.Text;
        if (text.Length >= 2 && text[^1] is '-' or '\u00AD' or '\u2010' && char.IsLetter(text[^2]))
            runs[^1] = last with { Text = text[..^1] };
        else
            runs[^1] = last with { Text = text + " " };
        runs.AddRange(b.Runs);

        return new PdfParagraphModel(runs, Math.Min(a.Left, b.Left), Math.Max(a.Right, b.Right), a.IsListItem,
            a.LineCount + b.LineCount, a.HasSibling || b.HasSibling)
        {
            Top = a.Top,
            Bottom = a.Bottom,
            FirstBaseline = a.FirstBaseline,
            FirstLineLeft = a.FirstLineLeft,
            BodyLeft = a.LineCount > 1 ? a.BodyLeft : b.FirstLineLeft,
            StartsBlock = a.StartsBlock,
            Alignment = a.Alignment,
        };
    }

    /// <summary>A space takes the style of the glyph after it (so "Input:" stays bold and the gap regular).</summary>
    private static void AddSpace(List<Item> items, PdfStyledGlyph next)
    {
        if (items.Count == 0 || items[^1].Text == " ")
            return;
        var style = next.Script == 0 ? next.Style : items[^1].Style;
        items.Add(new Item(" ", style, 0));
    }

    private static bool EndsWithHyphen(List<Item> items)
    {
        if (items.Count < 2)
            return false;
        var last = items[^1].Text;
        var before = items[^2].Text;
        return (last is "-" or "­" or "‐") && before.Length > 0 && char.IsLetter(before[^1]);
    }

    private static List<PdfRun> BuildRuns(List<Item> items, PdfTextStyle body)
    {
        var runs = new List<PdfRun>();
        var bodyFamily = string.IsNullOrEmpty(body.Family) ? "Times New Roman" : body.Family;
        var sb = new StringBuilder();
        PdfRun? format = null;

        void Flush()
        {
            if (format is not null && sb.Length > 0)
            {
                var text = DiacriticComposer.ComposeText(CleanText(sb.ToString()));
                if (text.Length > 0)
                    runs.Add(format with { Text = text });
            }

            sb.Clear();
        }

        foreach (var raw in items)
        {
            var item = raw;
            if (item.Text.Length == 1 && SymbolBullets.TryGetValue(item.Text[0], out var bullet))
                item = item with { Text = bullet, Style = item.Style with { Family = bodyFamily } };
            var family = string.IsNullOrEmpty(item.Style.Family) ? bodyFamily : item.Style.Family;
            var size = Math.Clamp(item.Style.HalfPoints / 2.0, 1, 400);
            var candidate = new PdfRun(string.Empty, family, size, item.Style.Bold, item.Style.Italic, item.Script);
            if (format is null || !SameFormat(format, candidate))
            {
                Flush();
                format = candidate;
            }

            sb.Append(item.Text);
        }

        Flush();
        TrimEnds(runs);
        return runs;
    }

    private static bool SameFormat(PdfRun a, PdfRun b) =>
        a.Family == b.Family && a.HalfPoints == b.HalfPoints && a.Bold == b.Bold && a.Italic == b.Italic && a.Script == b.Script;

    private static void TrimEnds(List<PdfRun> runs)
    {
        while (runs.Count > 0)
        {
            var trimmed = runs[0].Text.TrimStart();
            if (trimmed.Length == 0) { runs.RemoveAt(0); continue; }
            runs[0] = runs[0] with { Text = trimmed };
            break;
        }

        while (runs.Count > 0)
        {
            var trimmed = runs[^1].Text.TrimEnd();
            if (trimmed.Length == 0) { runs.RemoveAt(runs.Count - 1); continue; }
            runs[^1] = runs[^1] with { Text = trimmed };
            break;
        }
    }

    /// <summary>Maps ligatures to plain letters and removes characters that are invalid in XML 1.0.</summary>
    public static string CleanText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case 'ﬀ': sb.Append("ff"); continue;
                case 'ﬁ': sb.Append("fi"); continue;
                case 'ﬂ': sb.Append("fl"); continue;
                case 'ﬃ': sb.Append("ffi"); continue;
                case 'ﬄ': sb.Append("ffl"); continue;
                case 'ﬅ':
                case 'ﬆ': sb.Append("st"); continue;
            }

            if (c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD))
            {
                sb.Append(c);
            }
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                sb.Append(c).Append(text[i + 1]);
                i++;
            }
            // anything else (control characters, lone surrogates, U+FFFE/U+FFFF) is dropped
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}
