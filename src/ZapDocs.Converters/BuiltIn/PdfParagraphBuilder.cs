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

    /// <summary>One character of a paragraph under construction.</summary>
    private readonly record struct Item(string Text, PdfTextStyle Style, int Script);

    /// <summary>Splits a block (top-to-bottom lines) into paragraphs and appends them to <paramref name="output"/>.</summary>
    public static void Build(List<PdfLine> block, double pageWidth, PdfTextStyle body, List<PdfParagraphModel> output)
    {
        if (block.Count == 0)
            return;

        var blockLeft = block.Min(l => l.Left);
        var blockRight = block.Max(l => l.Right);
        var groups = new List<List<PdfLine>>();
        PdfLine? previous = null;
        foreach (var line in block)
        {
            if (previous is null || StartsParagraph(previous, line, blockLeft, blockRight, pageWidth, body,
                    groups[^1].Count > 0 && IsList(groups[^1][0])))
                groups.Add([]);
            groups[^1].Add(line);
            previous = line;
        }

        foreach (var group in groups)
        {
            var paragraph = BuildParagraph(group, pageWidth, body);
            if (paragraph is not null)
                output.Add(paragraph);
        }
    }

    private static bool IsList(PdfLine line) => ListMarker.IsMatch(line.StartText(8));

    private static bool StartsParagraph(
        PdfLine prev, PdfLine line, double blockLeft, double blockRight, double pageWidth, PdfTextStyle body, bool prevIsList)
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
        if (!prevIsList && indent >= 0.9 * size && prevIndent < 0.9 * size)
            return true;

        // The previous line ends early: it was the last line of its paragraph, unless both lines are centred
        // headline lines that wrap together.
        var width = blockRight - blockLeft;
        var prevShort = width > 12 * size && prev.Right < blockRight - 4 * size;
        if (prevShort)
        {
            var sameCentre = Math.Abs((prev.Left + prev.Right) / 2 - (line.Left + line.Right) / 2) <= 0.02 * pageWidth;
            var headline = prev.Size >= 1.2 * Math.Max(1, body.SizePt);
            if (!(sameCentre && headline))
                return true;
        }

        return false;
    }

    private static PdfParagraphModel? BuildParagraph(List<PdfLine> lines, double pageWidth, PdfTextStyle body)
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

        var paragraph = new PdfParagraphModel(runs, left, right, IsList(lines[0]), lines.Count, sibling);
        var textWidth = Math.Max(1, pageWidth - 2 * MarginPoints);
        var centre = (left + right) / 2;
        if (Math.Abs(centre - pageWidth / 2) <= 0.05 * pageWidth && right - left < 0.7 * textWidth)
            paragraph.Alignment = PdfAlignment.Center;
        return paragraph;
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

        foreach (var item in items)
        {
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
