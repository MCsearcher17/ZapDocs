using System.Globalization;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Exceptions;
using ZapDocs.Core;

namespace ZapDocs.Converters.PdfStyle;

public static partial class PdfStyleExtractor
{
    private const double GapFactor = 0.15;
    private const double SameLineFactor = 0.3;
    private const double AccentLineFactor = 0.7;
    private const double ScriptSizeFactor = 0.85;
    private const double ScriptOffsetFactor = 0.12;
    private const string FallbackBodyFamily = "Times New Roman";
    private const string MathFamily = "Cambria Math";

    private static readonly Dictionary<string, string> Ligatures = new(StringComparer.Ordinal)
    {
        ["ﬀ"] = "ff", ["ﬁ"] = "fi", ["ﬂ"] = "fl", ["ﬃ"] = "ffi",
        ["ﬄ"] = "ffl", ["ﬅ"] = "st", ["ﬆ"] = "st",
    };

    /// <summary>One visible glyph while the page is being processed (before lines and scripts are known).</summary>
    private sealed class Raw
    {
        public string Text = string.Empty;
        public PdfTextStyle Style;
        public double Left, Right, Baseline;
        public double InkBottom = double.NaN, InkTop = double.NaN;
        public bool SpaceBefore;
        public bool Upright = true;
        public int Script;
        public bool LineStart, GapBefore;
    }

    /// <summary>
    /// Reads every glyph of a PDF with its rendered size, Windows font family, bold/italic (from the font name and
    /// the font descriptor), merged diacritics, expanded ligatures, word gaps and sub/superscript position.
    /// Glyphs are in content-stream order, page by page. Font or page problems are logged and skipped; the call only
    /// fails for unreadable files.
    /// </summary>
    /// <param name="pdfPath">Path of the PDF file.</param>
    /// <param name="cancellationToken">Checked between pages.</param>
    /// <returns>The style map (empty glyph list when the PDF has no text).</returns>
    /// <exception cref="ConversionException">
    /// <see cref="ConversionErrorCode.EncryptedPdf"/>, <see cref="ConversionErrorCode.FileLocked"/> or
    /// <see cref="ConversionErrorCode.CorruptFile"/>.
    /// </exception>
    public static PdfStyleMap Extract(string pdfPath, CancellationToken cancellationToken)
    {
        lock (PdfPigGate.Sync)
        {
            return ExtractCore(pdfPath, cancellationToken);
        }
    }

    private static PdfStyleMap ExtractCore(string pdfPath, CancellationToken cancellationToken)
    {
        try
        {
            using var document = PdfDocument.Open(pdfPath);
            var pageCount = document.NumberOfPages;
            if (pageCount < 1)
                throw new ConversionException(ConversionErrorCode.CorruptFile, "The PDF file contains no pages.");

            var descriptors = new PdfFontDescriptorReader(document);
            var traitsCache = new Dictionary<string, PdfFontTraits>(StringComparer.Ordinal);
            var fontNames = new HashSet<string>(StringComparer.Ordinal);
            var raw = new List<Raw>();
            var pageOf = new List<int>();
            var rules = new List<PdfHorizontalRule>();
            var heights = new Dictionary<int, double>();
            var failedPages = 0;

            for (var number = 1; number <= pageCount; number++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var glyphs = ReadPageWithRetry(document, pdfPath, number, descriptors, traitsCache, fontNames, rules, heights);
                if (glyphs is null)
                {
                    failedPages++;
                    continue;
                }

                MergeAccents(glyphs);
                AnalyseLines(glyphs);
                foreach (var g in glyphs)
                {
                    raw.Add(g);
                    pageOf.Add(number);
                }
            }

            // Never report an unreadable PDF as an empty (or "scanned") one.
            if (failedPages == pageCount)
                throw new ConversionException(ConversionErrorCode.CorruptFile,
                    "None of the PDF pages could be read.");

            var map = BuildMap(raw, pageOf, pageCount, rules);
            map.PageHeights = heights;
            Log.Info(string.Create(CultureInfo.InvariantCulture,
                $"PDF style map: {pageCount} pages, {map.Glyphs.Count} glyphs, {fontNames.Count} fonts ({string.Join(", ", fontNames.Take(8))})"));
            return map;
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ConversionException)
        {
            throw MapReadException(ex);
        }
    }

    /// <summary>
    /// Reads one page; on failure tries once more with a freshly opened document (PdfPig occasionally loses a font
    /// resource). Returns null when the page stays unreadable — the caller counts it, it is logged here.
    /// </summary>
    private static List<Raw>? ReadPageWithRetry(PdfDocument document, string pdfPath, int number,
        PdfFontDescriptorReader descriptors, Dictionary<string, PdfFontTraits> traitsCache, HashSet<string> fontNames,
        List<PdfHorizontalRule> rules, Dictionary<int, double> heights)
    {
        try
        {
            var page = document.GetPage(number);
            descriptors.ScanPage(page);
            var glyphs = ReadPage(page, descriptors, traitsCache, fontNames);
            ReadRules(page, number, rules);
            heights[number] = page.Height;
            return glyphs;
        }
        catch (Exception first) when (first is not OperationCanceledException and not PdfDocumentEncryptedException)
        {
            Log.Warn($"Style extraction: page {number} of '{pdfPath}' failed ({first.GetType().Name}: {first.Message}); retrying.");
            try
            {
                using var fresh = PdfDocument.Open(pdfPath);
                var freshDescriptors = new PdfFontDescriptorReader(fresh);
                var page = fresh.GetPage(number);
                freshDescriptors.ScanPage(page);
                var glyphs = ReadPage(page, freshDescriptors, traitsCache, fontNames);
                ReadRules(page, number, rules);
                heights[number] = page.Height;
                return glyphs;
            }
            catch (Exception second) when (second is not OperationCanceledException and not PdfDocumentEncryptedException)
            {
                Log.Warn($"Style extraction skipped page {number} of '{pdfPath}': {second.GetType().Name}: {second.Message}");
                return null;
            }
        }
    }

    private static List<Raw> ReadPage(Page page, PdfFontDescriptorReader descriptors,
        Dictionary<string, PdfFontTraits> traitsCache, HashSet<string> fontNames)
    {
        var result = new List<Raw>();
        var pendingSpace = false;
        foreach (var letter in page.Letters)
        {
            var value = letter.Value;
            if (string.IsNullOrEmpty(value))
                continue;

            if (string.IsNullOrWhiteSpace(value))
            {
                pendingSpace = true;
                continue;
            }

            var pieces = SplitText(value);
            if (pieces.Count == 0)
                continue;

            var fontName = letter.FontName ?? string.Empty;
            fontNames.Add(fontName);
            var traits = GetTraits(letter, fontName, descriptors, traitsCache);
            var size = letter.PointSize > 0 ? letter.PointSize : letter.FontSize;
            if (!(size > 0))
                size = 10;

            var left = letter.StartBaseLine.X;
            var right = letter.EndBaseLine.X;
            if (right < left)
                (left, right) = (right, left);
            if (right - left < 1e-6 && letter.Width > 0)
                right = left + letter.Width;

            var step = (right - left) / pieces.Count;
            double inkBottom = double.NaN, inkTop = double.NaN;
            try
            {
                var box = letter.GlyphRectangle;
                if (box.Height > 0 && box.Height < 6 * size)
                {
                    inkBottom = box.Bottom;
                    inkTop = box.Top;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // No outline box for this glyph: positions use the baseline and size.
            }

            for (var k = 0; k < pieces.Count; k++)
            {
                result.Add(new Raw
                {
                    Text = pieces[k],
                    Style = new PdfTextStyle(traits.Family, size, traits.Bold, traits.Italic),
                    Left = left + k * step,
                    Right = left + (k + 1) * step,
                    Baseline = letter.StartBaseLine.Y,
                    InkBottom = inkBottom,
                    InkTop = inkTop,
                    SpaceBefore = pendingSpace && k == 0,
                    Upright = letter.TextOrientation == TextOrientation.Horizontal,
                });
            }

            pendingSpace = false;
        }

        return result;
    }

    /// <summary>Splits a letter value into visible text elements; ligatures become their letters, controls vanish.</summary>
    private static List<string> SplitText(string value)
    {
        var result = new List<string>();
        var elements = StringInfo.GetTextElementEnumerator(value);
        while (elements.MoveNext())
        {
            var element = (string)elements.Current;
            if (Ligatures.TryGetValue(element, out var expanded))
            {
                foreach (var c in expanded)
                    result.Add(c.ToString());
                continue;
            }

            if (element.All(ch => char.IsControl(ch) || char.GetUnicodeCategory(ch) == UnicodeCategory.Format
                || char.IsWhiteSpace(ch)))
                continue;

            result.Add(element);
        }

        return result;
    }

    private static PdfFontTraits GetTraits(Letter letter, string fontName, PdfFontDescriptorReader descriptors,
        Dictionary<string, PdfFontTraits> cache)
    {
        if (cache.TryGetValue(fontName, out var cached))
            return cached;

        PdfFontTraits traits;
        try
        {
            if (descriptors.TryGet(fontName, out var info))
            {
                traits = PdfFontClassifier.Classify(fontName, info.Weight, info.Flags, info.StemV, info.ItalicAngle);
                cache[fontName] = traits;
                return traits;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Font descriptor of '{fontName}' unusable: {ex.GetType().Name}: {ex.Message}");
        }

        // No readable descriptor: name only, plus the hints PdfPig derived itself. Not cached, a later page may bring the descriptor.
        traits = PdfFontClassifier.Classify(fontName, null, null, null, null);
        try
        {
            var details = letter.FontDetails;
            if (details is not null && traits.Family != MathFamily)
                traits = traits with { Bold = traits.Bold || details.IsBold, Italic = traits.Italic || details.IsItalic };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Font details of '{fontName}' unusable: {ex.GetType().Name}: {ex.Message}");
        }

        return traits;
    }

    /// <summary>Merges spacing accents into the letter they belong to, whichever order the content stream draws them in.</summary>
    private static void MergeAccents(List<Raw> glyphs)
    {
        for (var i = 0; i < glyphs.Count; i++)
        {
            var accent = glyphs[i];
            if (accent.Text.Length != 1 || !DiacriticComposer.IsSpacingAccent(accent.Text[0]) || !accent.Upright)
                continue;

            var bestIndex = -1;
            var bestScore = 0.0;
            string bestText = string.Empty;
            foreach (var candidate in new[] { i - 1, i + 1 })
            {
                if (candidate < 0 || candidate >= glyphs.Count)
                    continue;
                var letter = glyphs[candidate];
                if (!letter.Upright || Math.Abs(letter.Baseline - accent.Baseline) > AccentLineFactor * Math.Max(letter.Style.SizePt, accent.Style.SizePt))
                    continue;
                if (!DiacriticComposer.TryCompose(letter.Text, accent.Text[0], out var composed))
                    continue;

                var overlap = Math.Min(letter.Right, accent.Right) - Math.Max(letter.Left, accent.Left);
                var narrow = Math.Max(1e-6, Math.Min(letter.Right - letter.Left, accent.Right - accent.Left));
                var score = 0.0;
                if (overlap >= 0.3 * narrow)
                    score = 1 + overlap / narrow;
                else if (accent.Text[0] != '`')
                {
                    // Adjacent without overlap: accent right after the letter, or right before it, no word gap between.
                    var gap = candidate < i ? accent.Left - letter.Right : letter.Left - accent.Right;
                    var spaced = candidate < i ? accent.SpaceBefore : letter.SpaceBefore;
                    if (!spaced && gap >= -0.05 * accent.Style.SizePt && gap <= 0.2 * accent.Style.SizePt)
                        score = 0.5;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestIndex = candidate;
                    bestText = composed;
                }
            }

            if (bestIndex < 0)
                continue;

            var target = glyphs[bestIndex];
            target.Text = bestText;
            target.SpaceBefore |= accent.SpaceBefore && bestIndex > i;
            glyphs.RemoveAt(i);
            if (bestIndex < i)
                i--;
        }
    }

    /// <summary>Finds lines, word gaps and sub/superscripts. Glyphs must already have merged accents.</summary>
    /// <summary>
    /// A raised/lowered smaller glyph right next to the previous one (or the step back to the baseline after it) is
    /// part of the same line, e.g. the degree ring of "40°C" (LaTeX ^\circ, 4.8 pt above the baseline).
    /// </summary>
    private static bool IsScriptStep(Raw p, Raw g, double size)
    {
        var small = Math.Min(p.Style.SizePt, g.Style.SizePt);
        var adjacent = g.Left >= p.Right - 0.1 * size && g.Left - p.Right <= 0.6 * size;
        return adjacent
            && small <= ScriptSizeFactor * size
            && Math.Abs(g.Baseline - p.Baseline) <= 0.6 * size;
    }

    private static void AnalyseLines(List<Raw> glyphs)
    {
        var lineStartIndex = 0;
        for (var i = 0; i < glyphs.Count; i++)
        {
            var g = glyphs[i];
            var newLine = i == 0 || !g.Upright || !glyphs[i - 1].Upright;
            if (!newLine)
            {
                var p = glyphs[i - 1];
                var size = Math.Max(p.Style.SizePt, g.Style.SizePt);
                newLine = (Math.Abs(g.Baseline - p.Baseline) > SameLineFactor * size && !IsScriptStep(p, g, size))
                    || g.Left < p.Left - 0.1 * size;
            }

            if (newLine)
            {
                if (i > 0)
                    MarkScripts(glyphs, lineStartIndex, i);
                lineStartIndex = i;
                g.LineStart = true;
                g.GapBefore = false;
            }
            else
            {
                var p = glyphs[i - 1];
                var size = Math.Max(p.Style.SizePt, g.Style.SizePt);
                g.GapBefore = g.SpaceBefore || g.Left - p.Right >= GapFactor * size;
            }
        }

        if (glyphs.Count > 0)
            MarkScripts(glyphs, lineStartIndex, glyphs.Count);
    }

    private static void MarkScripts(List<Raw> glyphs, int from, int to)
    {
        if (to - from < 2 || !glyphs[from].Upright)
            return;

        var counts = new Dictionary<double, int>();
        for (var i = from; i < to; i++)
        {
            var key = Math.Round(glyphs[i].Style.SizePt * 2, MidpointRounding.AwayFromZero) / 2;
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        var dominant = counts.OrderByDescending(p => p.Value).ThenByDescending(p => p.Key).First().Key;
        var baselines = new List<double>();
        for (var i = from; i < to; i++)
        {
            if (Math.Abs(glyphs[i].Style.SizePt - dominant) <= 0.5)
                baselines.Add(glyphs[i].Baseline);
        }

        if (baselines.Count == 0)
            return;
        baselines.Sort();
        var lineBaseline = baselines[baselines.Count / 2];

        for (var i = from; i < to; i++)
        {
            var g = glyphs[i];
            var offset = g.Baseline - lineBaseline;
            if (g.Style.SizePt <= ScriptSizeFactor * dominant && Math.Abs(offset) >= ScriptOffsetFactor * dominant)
                g.Script = offset < 0 ? -1 : 1;
        }
    }

    private static PdfStyleMap BuildMap(List<Raw> raw, List<int> pageOf, int pageCount, List<PdfHorizontalRule> rules)
    {
        // Pass 1: body family from glyphs whose font family is known.
        var known = new List<PdfStyledGlyph>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
        {
            if (raw[i].Style.Family.Length > 0)
                known.Add(ToGlyph(raw[i], pageOf[i], raw[i].Style));
        }

        var bodyFamily = known.Count > 0 ? PdfStyleStatistics.BodyStyle(known).Family : FallbackBodyFamily;

        // Pass 2: glyphs of Computer Modern text fonts take the body family, except real math symbols.
        var glyphs = new List<PdfStyledGlyph>(raw.Count);
        for (var i = 0; i < raw.Count; i++)
        {
            var r = raw[i];
            var style = r.Style;
            if (style.Family.Length == 0)
                style = style with { Family = IsMathSymbol(r.Text) ? MathFamily : bodyFamily };
            glyphs.Add(ToGlyph(r, pageOf[i], style));
        }

        return new PdfStyleMap(glyphs, pageCount, rules);
    }

    private static PdfStyledGlyph ToGlyph(Raw r, int page, PdfTextStyle style) =>
        new(r.Text, style, page, r.Left, r.Baseline, Math.Max(0, r.Right - r.Left), r.GapBefore, r.LineStart, r.Script,
            r.InkBottom, r.InkTop);

    private static bool IsMathSymbol(string text) =>
        text.Length > 0 && CharUnicodeInfo.GetUnicodeCategory(text, 0) == UnicodeCategory.MathSymbol;

    private static ConversionException MapReadException(Exception ex)
    {
        if (ex is PdfDocumentEncryptedException || MentionsEncryption(ex.Message))
            return new ConversionException(ConversionErrorCode.EncryptedPdf,
                "This PDF is password protected. Remove the password first and try again.", ex);

        if (ex is IOException io && ((io.HResult & 0xFFFF) is 32 or 33))
            return new ConversionException(ConversionErrorCode.FileLocked, "The file is in use by another program.", ex);

        return new ConversionException(ConversionErrorCode.CorruptFile,
            "The PDF file could not be read (it may be damaged or not a PDF): " + ex.Message, ex);
    }

    private static bool MentionsEncryption(string? message) =>
        message is not null
        && (message.Contains("password", StringComparison.OrdinalIgnoreCase)
            || message.Contains("encrypt", StringComparison.OrdinalIgnoreCase));
}
