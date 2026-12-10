using System.Text;

namespace ZapDocs.Converters.BuiltIn.DocxPdf;

/// <summary>Font style of a piece of text.</summary>
internal readonly record struct TextStyle(bool Bold, bool Italic, double Size, bool Underline);

/// <summary>A word, a run of spaces, a tab or a forced line break.</summary>
internal sealed class LayoutToken
{
    public string Text = string.Empty;
    public TtfFont Font = null!;
    public TextStyle Style;
    public double Width;
    public bool IsSpace;
    public bool IsTab;
    public bool IsBreak;
}

/// <summary>One laid out line; <see cref="X"/> is relative to the paragraph's left edge.</summary>
internal sealed class LaidLine
{
    public List<LayoutToken> Tokens { get; } = new();
    public TtfFont RefFont { get; set; } = null!;
    public double X { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public double MaxSize { get; set; }
    public string? Marker { get; set; }
    public double MarkerX { get; set; }
    public TtfFont? MarkerFont { get; set; }
    public double MarkerSize { get; set; }
}

/// <summary>A paragraph broken into lines; independent of any page.</summary>
internal sealed class LaidParagraph
{
    public List<LaidLine> Lines { get; } = new();
    public double Before { get; set; }
    public double After { get; set; }
    public double TotalHeight => Lines.Sum(l => l.Height);
}

/// <summary>Word wrapping with real glyph advances.</summary>
internal sealed class ParagraphLayouter
{
    public const double LineFactor = 1.25;
    public const double DefaultSize = 11;
    public const double ListIndentPerLevel = 18;
    private const double TabStop = 36;

    private readonly FontFamilySet _fonts;

    public ParagraphLayouter(FontFamilySet fonts) { _fonts = fonts; }

    public static double HeadingSize(int level) => level switch { 1 => 20, 2 => 16, 3 => 13, _ => 11 };

    public double Measure(TtfFont font, string text, double size)
    {
        long units = 0;
        foreach (var r in text.EnumerateRunes())
            units += font.Advance(font.GetGlyph(r.Value));
        return units * size / font.UnitsPerEm;
    }

    public LaidParagraph Layout(DocParagraph p, double width)
    {
        var result = new LaidParagraph
        {
            Before = Math.Clamp(p.SpaceBeforePt ?? (p.HeadingLevel > 0 ? 10 : 0), 0, 72),
            After = Math.Clamp(p.SpaceAfterPt ?? (p.HeadingLevel > 0 ? 4 : 6), 0, 72),
        };

        var baseSize = p.HeadingLevel > 0 ? HeadingSize(p.HeadingLevel) : ClampSize(p.Runs.FirstOrDefault()?.FontSizePt);
        var baseFont = _fonts.Get(p.HeadingLevel > 0, false);
        var indent = p.List is null ? 0 : ListIndentPerLevel * (Math.Max(0, p.List.Level) + 1);
        var avail = Math.Max(20, width - indent);

        var tokens = Tokenize(p);
        var lines = Wrap(tokens, avail, baseSize, baseFont);

        foreach (var line in lines)
        {
            var offset = p.Alignment switch
            {
                DocAlign.Center => Math.Max(0, (avail - line.Width) / 2),
                DocAlign.Right => Math.Max(0, avail - line.Width),
                _ => 0,
            };
            line.X = indent + offset;
            result.Lines.Add(line);
        }

        if (p.List is { Marker.Length: > 0 } list && result.Lines.Count > 0)
        {
            var first = result.Lines[0];
            var firstToken = first.Tokens.FirstOrDefault(t => !t.IsSpace && !t.IsTab);
            var bold = firstToken?.Style.Bold ?? p.HeadingLevel > 0;
            var font = _fonts.Get(bold, false);
            var size = firstToken?.Style.Size ?? baseSize;
            first.Marker = list.Marker;
            first.MarkerFont = font;
            first.MarkerSize = size;
            first.MarkerX = Math.Max(0, indent - 4 - Measure(font, list.Marker, size));
        }
        return result;
    }

    private static double ClampSize(double? size) => size is > 0 ? Math.Clamp(size.Value, 4, 72) : DefaultSize;

    private List<LayoutToken> Tokenize(DocParagraph p)
    {
        var tokens = new List<LayoutToken>();
        foreach (var run in p.Runs)
        {
            var size = p.HeadingLevel > 0 ? HeadingSize(p.HeadingLevel) : ClampSize(run.FontSizePt);
            var bold = p.HeadingLevel > 0 || run.Bold;
            var style = new TextStyle(bold, run.Italic, size, run.Underline);
            var font = _fonts.Get(bold, run.Italic);
            var text = Sanitize(run.Text);

            var word = new StringBuilder();
            var spaces = 0;
            void FlushWord()
            {
                if (word.Length > 0) { tokens.Add(Make(word.ToString(), font, style)); word.Clear(); }
            }
            void FlushSpaces()
            {
                if (spaces > 0) { tokens.Add(Make(new string(' ', spaces), font, style, isSpace: true)); spaces = 0; }
            }

            foreach (var c in text)
            {
                if (c == ' ') { FlushWord(); spaces++; }
                else if (c == '\t') { FlushWord(); FlushSpaces(); tokens.Add(new LayoutToken { Text = "\t", Font = font, Style = style, IsTab = true }); }
                else if (c == '\n') { FlushWord(); FlushSpaces(); tokens.Add(new LayoutToken { Text = "\n", Font = font, Style = style, IsBreak = true }); }
                else { FlushSpaces(); word.Append(c); }
            }
            FlushWord();
            FlushSpaces();
        }
        return tokens;
    }

    private LayoutToken Make(string text, TtfFont font, TextStyle style, bool isSpace = false) => new()
    {
        Text = text,
        Font = font,
        Style = style,
        IsSpace = isSpace,
        Width = Measure(font, text, style.Size),
    };

    private static string Sanitize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            switch (c)
            {
                case '\u00A0' or '\u2007' or '\u202F' or '\u2002' or '\u2003' or '\u2004' or '\u2005' or '\u2006' or '\u2008' or '\u2009' or '\u200A':
                    sb.Append(' ');
                    break;
                case '\u2011':
                    sb.Append('-');
                    break;
                case '\u2028':
                    sb.Append('\n');
                    break;
                case '\u00AD' or '\u200B' or '\u200C' or '\u200D' or '\u200E' or '\u200F' or '\u2060' or '\uFEFF' or '\r':
                    break;
                default:
                    if (c >= ' ' || c == '\t' || c == '\n') sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    private List<LaidLine> Wrap(List<LayoutToken> tokens, double avail, double baseSize, TtfFont baseFont)
    {
        var lines = new List<LaidLine>();
        var cur = new LaidLine();
        double x = 0;
        var hasContent = false;
        var continuation = false;

        void EndLine(bool wrapped)
        {
            while (cur.Tokens.Count > 0 && cur.Tokens[^1].IsSpace) cur.Tokens.RemoveAt(cur.Tokens.Count - 1);
            cur.Width = cur.Tokens.Sum(t => t.Width);
            if (cur.Tokens.Count > 0)
            {
                cur.MaxSize = cur.Tokens.Max(t => t.Style.Size);
                cur.RefFont = cur.Tokens[0].Font;
            }
            else
            {
                cur.MaxSize = baseSize;
                cur.RefFont = baseFont;
            }
            cur.Height = cur.MaxSize * LineFactor;
            lines.Add(cur);
            cur = new LaidLine();
            x = 0;
            hasContent = false;
            continuation = wrapped;
        }

        foreach (var t in tokens)
        {
            if (t.IsBreak)
            {
                EndLine(false);
                continue;
            }
            if (t.IsTab)
            {
                var next = (Math.Floor(x / TabStop) + 1) * TabStop;
                t.Width = next - x;
                x = next;
                cur.Tokens.Add(t);
                continue;
            }
            if (t.IsSpace)
            {
                if (continuation && cur.Tokens.Count == 0) continue;
                cur.Tokens.Add(t);
                x += t.Width;
                continue;
            }

            if (x + t.Width <= avail + 0.01)
            {
                cur.Tokens.Add(t);
                x += t.Width;
                hasContent = true;
                continue;
            }
            if (hasContent) EndLine(true);
            if (t.Width <= avail)
            {
                cur.Tokens.Add(t);
                x = t.Width;
                hasContent = true;
                continue;
            }

            // A single word wider than the line: break it between characters.
            if (cur.Tokens.Count > 0) EndLine(true);
            var chunk = new StringBuilder();
            double chunkW = 0;
            foreach (var rune in t.Text.EnumerateRunes())
            {
                var rs = rune.ToString();
                var rw = Measure(t.Font, rs, t.Style.Size);
                if (chunk.Length > 0 && chunkW + rw > avail)
                {
                    cur.Tokens.Add(Make(chunk.ToString(), t.Font, t.Style));
                    EndLine(true);
                    chunk.Clear();
                    chunkW = 0;
                }
                chunk.Append(rs);
                chunkW += rw;
            }
            if (chunk.Length > 0)
            {
                cur.Tokens.Add(Make(chunk.ToString(), t.Font, t.Style));
                x = chunkW;
                hasContent = true;
            }
        }
        EndLine(false);
        return lines;
    }
}

/// <summary>Draws a <see cref="LaidLine"/> on a page.</summary>
internal static class LinePainter
{
    public static void Draw(PdfDocumentWriter pdf, PdfPageBuilder page, LaidLine line, double originX, double lineTop)
    {
        var upem = line.RefFont.UnitsPerEm;
        var asc = line.RefFont.Ascender / (double)upem;
        var desc = line.RefFont.Descender / (double)upem;
        var contentH = (asc - desc) * line.MaxSize;
        var leading = line.Height - contentH;
        var baseline = lineTop - leading / 2 - asc * line.MaxSize;

        if (line.Marker is { Length: > 0 } && line.MarkerFont is not null)
            page.Text(pdf.GetFont(line.MarkerFont), line.MarkerSize, originX + line.MarkerX, baseline, line.Marker);

        var x = originX + line.X;
        LayoutToken? first = null;
        var sb = new StringBuilder();
        var startX = x;
        double groupW = 0;

        void Flush()
        {
            if (first is null || sb.Length == 0) { first = null; return; }
            var text = sb.ToString();
            var size = first.Style.Size;
            page.Text(pdf.GetFont(first.Font), size, startX, baseline, text);
            if (first.Style.Underline && text.Trim().Length > 0)
            {
                var uy = baseline - size * 0.12;
                page.Line(startX, uy, startX + groupW, uy, Math.Max(0.5, size * 0.05));
            }
            sb.Clear();
            first = null;
            groupW = 0;
        }

        foreach (var t in line.Tokens)
        {
            if (t.IsTab)
            {
                Flush();
                x += t.Width;
                continue;
            }
            if (first is not null && (!ReferenceEquals(first.Font, t.Font) || first.Style != t.Style)) Flush();
            if (first is null) { first = t; startX = x; }
            sb.Append(t.Text);
            groupW += t.Width;
            x += t.Width;
        }
        Flush();
    }
}
