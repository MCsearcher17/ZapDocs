namespace ZapDocs.Converters.PdfStyle;

public static partial class DocxStyleRestorer
{
    /// <summary>Aligns the characters of a part with the PDF glyphs (headers and footers: page 1 first, then any page).</summary>
    private sealed class PartAligner
    {
        private readonly string[] _pdfTexts;
        private readonly string[] _page1Texts;
        private readonly int[] _page1Index;
        private readonly CancellationToken _ct;

        public PartAligner(IReadOnlyList<PdfStyledGlyph> glyphs, CancellationToken ct)
        {
            _ct = ct;
            _pdfTexts = new string[glyphs.Count];
            var firstPage = int.MaxValue;
            for (var i = 0; i < glyphs.Count; i++)
            {
                _pdfTexts[i] = glyphs[i].Text;
                firstPage = Math.Min(firstPage, glyphs[i].Page);
            }

            var index = new List<int>();
            for (var i = 0; i < glyphs.Count; i++)
            {
                if (glyphs[i].Page == firstPage)
                    index.Add(i);
            }
            _page1Index = index.ToArray();
            _page1Texts = _page1Index.Select(i => _pdfTexts[i]).ToArray();
        }

        public int[] Align(PartData part)
        {
            var texts = new List<string>();
            var segments = new List<int>();
            var segment = 0;
            foreach (var para in part.Paragraphs)
            {
                if (para.Chars.Count == 0)
                    continue;
                foreach (var ch in para.Chars)
                {
                    texts.Add(ch.Text);
                    segments.Add(segment);
                }
                segment++;
            }
            if (texts.Count == 0)
                return [];

            if (!Wx.IsHeaderOrFooter(part.Name))
                return GlyphAligner.Align(_pdfTexts, texts, segments, _ct);

            var result = new int[texts.Count];
            Array.Fill(result, -1);
            if (_page1Texts.Length > 0)
            {
                var first = GlyphAligner.Align(_page1Texts, texts, segments, _ct);
                for (var i = 0; i < first.Length; i++)
                {
                    if (first[i] >= 0)
                        result[i] = _page1Index[first[i]];
                }
            }

            var rest = new List<int>();
            for (var i = 0; i < result.Length; i++)
            {
                if (result[i] < 0)
                    rest.Add(i);
            }
            if (rest.Count > 0)
            {
                var restTexts = rest.Select(i => texts[i]).ToList();
                var restSegments = rest.Select(i => segments[i]).ToList();
                var second = GlyphAligner.Align(_pdfTexts, restTexts, restSegments, _ct);
                for (var q = 0; q < second.Length; q++)
                {
                    if (second[q] >= 0)
                        result[rest[q]] = second[q];
                }
            }
            return result;
        }
    }

    /// <summary>
    /// Turns the matched glyphs of one paragraph into per-character targets: PDF family/size/bold/italic, the line size
    /// for sub/superscript, inheritance for isolated unmatched characters and the restored word gaps.
    /// </summary>
    private static ParaPlan BuildPlan(DocPara para, int[] match, int offset, IReadOnlyList<PdfStyledGlyph> glyphs, int bodyHp)
    {
        var chars = para.Chars;
        var n = chars.Count;
        var targets = new DocxTarget?[n];

        for (var k = 0; k < n; k++)
        {
            var j = match[offset + k];
            if (j < 0)
                continue;

            var style = glyphs[j].Style;
            // The PDF position decides sub/superscript: Word's PDF reflow often keeps a LaTeX subscript (v_OUT, I_C,
            // 10^-16) on the baseline in a smaller size, or turns it into a superscript. A glyph the PDF shows on the
            // baseline keeps what Word did.
            var va = glyphs[j].Script != 0 ? glyphs[j].Script : chars[k].VertAlign;
            var hp = va != 0 ? SurroundingHalfPoints(chars, match, offset, glyphs, k, bodyHp) : style.HalfPoints;
            if (string.IsNullOrWhiteSpace(style.Family) || hp < 2 || hp > 3276)
                continue;
            targets[k] = new DocxTarget(style.Family, hp, style.Bold, style.Italic, va);
        }

        // An unmatched character between two characters with the same target takes that target (quotes, odd glyphs).
        var prev = new DocxTarget?[n];
        var next = new DocxTarget?[n];
        DocxTarget? last = null;
        for (var k = 0; k < n; k++)
        {
            prev[k] = last;
            if (targets[k] != null)
                last = targets[k];
        }
        last = null;
        for (var k = n - 1; k >= 0; k--)
        {
            next[k] = last;
            if (targets[k] != null)
                last = targets[k];
        }
        for (var k = 0; k < n; k++)
        {
            if (targets[k] == null && prev[k] != null && next[k] != null && prev[k] == next[k])
                targets[k] = prev[k];
        }

        var space = new bool[n];
        for (var k = 0; k + 1 < n; k++)
        {
            var j1 = match[offset + k];
            var j2 = match[offset + k + 1];
            if (j1 < 0 || j2 != j1 + 1)
                continue;

            var c1 = chars[k];
            var c2 = chars[k + 1];
            // Never put a space in front of, or inside, a sub/superscript ("V" + "max"). Leaving a script is
            // fine when the PDF shows a gap there ("V_O = V_P").
            if (c2.Pos != c1.Pos + 1 || c2.VertAlign != 0)
                continue;

            var g1 = glyphs[j1];
            var g2 = glyphs[j2];
            if (g2.LineStart || g2.Script != 0)
                continue;
            if (!g2.GapBefore && !IsMathGap(g1, g2))
                continue;
            if (NoSpaceBefore(c2.Text) || NoSpaceAfter(c1.Text))
                continue;
            space[k] = true;
        }

        return new ParaPlan
        {
            Text = string.Concat(chars.Select(c => c.Text)),
            Targets = targets,
            SpaceAfter = space,
        };
    }

    /// <summary>Half-points of the nearest baseline character of the paragraph (sub/superscripts use the line size).</summary>
    private static int SurroundingHalfPoints(
        List<DocChar> chars, int[] match, int offset, IReadOnlyList<PdfStyledGlyph> glyphs, int k, int bodyHp)
    {
        var n = chars.Count;
        for (var d = 1; d <= 60; d++)
        {
            foreach (var kk in new[] { k - d, k + d })
            {
                if (kk < 0 || kk >= n || chars[kk].VertAlign != 0)
                    continue;
                var j = match[offset + kk];
                if (j >= 0 && glyphs[j].Script == 0)
                    return glyphs[j].Style.HalfPoints;
            }
        }
        return bodyHp;
    }

    /// <summary>
    /// LaTeX's math spacing in running text, narrower than a word space: around a binary operator
    /// ("0.5 µA × 10 kΩ + 0.69") and the thin space between a number and its unit ("0.7014 V", "10 kΩ").
    /// Word's reflow drops these gaps.
    /// </summary>
    private static bool IsMathGap(PdfStyledGlyph g1, PdfStyledGlyph g2)
    {
        if (g1.Page != g2.Page || g1.Text.Length != 1 || g2.Text.Length != 1)
            return false;
        var size = Math.Max(g1.Style.HalfPoints, g2.Style.HalfPoints) / 2.0;
        var gap = g2.Left - (g1.Left + g1.Width);
        if (gap < PdfMathReader.ThinGap * size || gap > 2 * size)
            return false;
        char a = g1.Text[0], b = g2.Text[0];
        const string binary = "×+−±∓·÷";
        if (binary.Contains(a) || binary.Contains(b))
            return true;
        return char.IsDigit(a) && (char.IsLetter(b) || "µΩ°%".Contains(b));
    }

    private static bool NoSpaceBefore(string text) => text.Length == 1 && ",.;:!?)]}".Contains(text[0]);

    private static bool NoSpaceAfter(string text) => text.Length == 1 && "([{".Contains(text[0]);
}
