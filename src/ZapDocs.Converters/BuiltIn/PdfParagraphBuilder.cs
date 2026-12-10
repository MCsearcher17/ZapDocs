using System.Text;
using System.Text.RegularExpressions;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Turns text blocks (lines of words) into paragraphs: list splitting, de-hyphenation, run merging, alignment.</summary>
internal static class PdfParagraphBuilder
{
    /// <summary>Bullet characters, "-", "*", private-use symbol glyphs, or "1." / "1)" at the start of a line.</summary>
    private static readonly Regex ListMarker = new(
        @"^(?:[•●▪■◦○·‣⁃–—\-*\p{Co}](?:\s|$)|\d{1,3}[.)]\s)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Horizontal page margin assumed for the "centred" test (points); matches the DOCX margin.</summary>
    public const double MarginPoints = 54;

    public static void Build(PdfBlock block, double pageWidth, List<PdfParagraphModel> output)
    {
        var groups = new List<List<IReadOnlyList<PdfWord>>>();
        double previousSize = 0;
        foreach (var line in block.Lines)
        {
            if (line.Count == 0)
                continue;

            // A clearly different font size means a different paragraph (e.g. a heading directly above body text).
            var lineSize = LineSize(line);
            if (groups.Count == 0 || ListMarker.IsMatch(JoinWords(line)) || Math.Abs(lineSize - previousSize) >= 1.5)
                groups.Add([]);
            groups[^1].Add(line);
            previousSize = lineSize;
        }

        foreach (var group in groups)
        {
            var paragraph = BuildParagraph(group, pageWidth);
            if (paragraph is not null)
                output.Add(paragraph);
        }
    }

    /// <summary>Font size that covers most characters of the line.</summary>
    private static double LineSize(IReadOnlyList<PdfWord> line) =>
        line.GroupBy(w => w.Size)
            .OrderByDescending(g => g.Sum(w => w.Text.Length))
            .ThenByDescending(g => g.Key)
            .First().Key;

    private sealed class Token
    {
        public Token(string text, PdfWord source) { Text = text; Source = source; }
        public string Text { get; set; }
        public PdfWord Source { get; }
        public bool Glue { get; set; }
    }

    private static PdfParagraphModel? BuildParagraph(List<IReadOnlyList<PdfWord>> lines, double pageWidth)
    {
        var tokens = new List<Token>();
        double left = double.MaxValue, right = double.MinValue;

        for (var li = 0; li < lines.Count; li++)
        {
            var firstOfLine = true;
            foreach (var word in lines[li])
            {
                var text = CleanText(word.Text);
                left = Math.Min(left, word.Left);
                right = Math.Max(right, word.Right);
                if (text.Length == 0)
                    continue;

                var token = new Token(text, word);
                if (firstOfLine && li > 0 && tokens.Count > 0)
                {
                    var prev = tokens[^1];
                    if (EndsWithHyphen(prev.Text) && char.IsLower(text[0]))
                    {
                        prev.Text = prev.Text[..^1];
                        token.Glue = true;
                    }
                }

                firstOfLine = false;
                tokens.Add(token);
            }
        }

        if (tokens.Count == 0)
            return null;

        // Merge adjacent tokens with identical formatting into runs.
        var runs = new List<PdfRun>();
        var sb = new StringBuilder();
        PdfWord? current = null;
        foreach (var token in tokens)
        {
            var src = token.Source;
            var needSpace = current is not null && !token.Glue;
            if (current is not null && !SameFormat(current, src))
            {
                if (needSpace)
                    sb.Append(' ');
                Flush(runs, sb, current);
                current = src;
            }
            else
            {
                if (needSpace)
                    sb.Append(' ');
                current ??= src;
            }

            sb.Append(token.Text);
        }

        if (current is not null)
            Flush(runs, sb, current);

        TrimEnds(runs);
        if (runs.Count == 0)
            return null;

        var (size, bold) = Dominant(runs);
        var isList = ListMarker.IsMatch(JoinWords(lines[0]));
        var paragraph = new PdfParagraphModel(runs, size, bold, left, right, isList);

        var textWidth = Math.Max(1, pageWidth - 2 * MarginPoints);
        var centre = (left + right) / 2;
        if (Math.Abs(centre - pageWidth / 2) <= 0.05 * pageWidth && right - left < 0.7 * textWidth)
            paragraph.Alignment = PdfAlignment.Center;
        return paragraph;
    }

    private static bool SameFormat(PdfWord a, PdfWord b) =>
        a.Bold == b.Bold && a.Italic == b.Italic && a.Size.Equals(b.Size);

    private static void Flush(List<PdfRun> runs, StringBuilder sb, PdfWord format)
    {
        if (sb.Length > 0)
            runs.Add(new PdfRun(sb.ToString(), format.Bold, format.Italic, format.Size));
        sb.Clear();
    }

    private static void TrimEnds(List<PdfRun> runs)
    {
        while (runs.Count > 0)
        {
            var first = runs[0];
            var trimmed = first.Text.TrimStart();
            if (trimmed.Length == 0) { runs.RemoveAt(0); continue; }
            runs[0] = first with { Text = trimmed };
            break;
        }

        while (runs.Count > 0)
        {
            var last = runs[^1];
            var trimmed = last.Text.TrimEnd();
            if (trimmed.Length == 0) { runs.RemoveAt(runs.Count - 1); continue; }
            runs[^1] = last with { Text = trimmed };
            break;
        }
    }

    private static (double Size, bool Bold) Dominant(List<PdfRun> runs)
    {
        var sizes = new Dictionary<double, int>();
        var total = 0;
        var boldChars = 0;
        foreach (var run in runs)
        {
            var n = run.Text.Length;
            sizes[run.Size] = sizes.GetValueOrDefault(run.Size) + n;
            total += n;
            if (run.Bold)
                boldChars += n;
        }

        var size = sizes.OrderByDescending(kv => kv.Value).ThenByDescending(kv => kv.Key).First().Key;
        return (size, boldChars * 2 > total);
    }

    private static string JoinWords(IReadOnlyList<PdfWord> line) =>
        string.Join(' ', line.Select(w => w.Text.Trim())).Trim();

    private static bool EndsWithHyphen(string text) =>
        text.Length >= 2 && (text[^1] == '-' || text[^1] == '\u00AD') && char.IsLetter(text[^2]);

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

    /// <summary>Rounds a font size to the nearest half point (stable run merging) and clamps it to a sane range.</summary>
    public static double NormalizeSize(double size)
    {
        if (double.IsNaN(size) || double.IsInfinity(size) || size <= 0)
            return 11;
        return Math.Clamp(Math.Round(size * 2, MidpointRounding.AwayFromZero) / 2, 1, 400);
    }
}
