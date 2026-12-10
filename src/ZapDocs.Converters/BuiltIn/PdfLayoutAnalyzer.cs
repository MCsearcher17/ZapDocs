using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Tokens;
using ZapDocs.Core;
// 'Word' alone would resolve to the namespace ZapDocs.Converters.Word, so the PdfPig type gets an alias.
using PdfPigWord = UglyToad.PdfPig.Content.Word;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Reads one PDF page with PdfPig and produces the neutral <see cref="PdfPageModel"/>.</summary>
internal static class PdfLayoutAnalyzer
{
    private const double DefaultFontSize = 11;

    /// <summary>Analyses a page. <paramref name="letterCount"/> is the number of non-blank glyphs found on it.</summary>
    public static PdfPageModel Analyze(Page page, out int letterCount)
    {
        var model = new PdfPageModel(page.Width, page.Height);

        letterCount = 0;
        foreach (var letter in page.Letters)
        {
            if (!string.IsNullOrWhiteSpace(letter.Value))
                letterCount++;
        }

        if (letterCount > 0)
        {
            var words = NearestNeighbourWordExtractor.Instance.GetWords(page.Letters)
                .Where(w => !string.IsNullOrWhiteSpace(w.Text))
                .ToList();

            foreach (var block in BuildBlocks(words))
                PdfParagraphBuilder.Build(block, page.Width, model.Paragraphs);
        }

        model.Images.AddRange(ExtractImages(page));
        return model;
    }

    private static List<PdfBlock> BuildBlocks(List<PdfPigWord> words)
    {
        if (words.Count == 0)
            return [];

        try
        {
            var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
            var ordered = UnsupervisedReadingOrderDetector.Instance.Get(blocks).ToList();

            // Sanity check: the layout algorithms must not lose text.
            if (ordered.Count == blocks.Count)
            {
                var result = new List<PdfBlock>(ordered.Count);
                foreach (var block in ordered)
                {
                    var lines = block.TextLines
                        .Select(l => (IReadOnlyList<PdfWord>)l.Words.Select(ToWord).ToList())
                        .Where(l => l.Count > 0)
                        .ToList();
                    if (lines.Count > 0)
                        result.Add(new PdfBlock(lines));
                }

                if (result.Sum(b => b.Lines.Sum(l => l.Count)) == words.Count)
                    return result;
            }

            Log.Warn("PDF layout analysis lost words; using simple line grouping.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"PDF layout analysis failed ({ex.GetType().Name}: {ex.Message}); using simple line grouping.");
        }

        return SimpleBlocks(words.Select(ToWord).ToList());
    }

    /// <summary>Fallback: lines top to bottom, words left to right; a larger vertical gap starts a new block.</summary>
    internal static List<PdfBlock> SimpleBlocks(List<PdfWord> words)
    {
        var sorted = words
            .OrderByDescending(w => (w.Top + w.Bottom) / 2)
            .ThenBy(w => w.Left)
            .ToList();

        var lines = new List<List<PdfWord>>();
        foreach (var word in sorted)
        {
            var centre = (word.Top + word.Bottom) / 2;
            var height = Math.Max(1, word.Top - word.Bottom);
            if (lines.Count > 0)
            {
                var last = lines[^1];
                var lastCentre = last.Average(w => (w.Top + w.Bottom) / 2);
                if (Math.Abs(lastCentre - centre) <= height * 0.5)
                {
                    last.Add(word);
                    continue;
                }
            }

            lines.Add([word]);
        }

        var blocks = new List<PdfBlock>();
        var current = new List<IReadOnlyList<PdfWord>>();
        double prevBottom = 0, prevHeight = 0;
        foreach (var line in lines)
        {
            line.Sort((a, b) => a.Left.CompareTo(b.Left));
            var top = line.Max(w => w.Top);
            var bottom = line.Min(w => w.Bottom);
            var height = Math.Max(1, top - bottom);
            if (current.Count > 0 && prevBottom - top > 0.7 * Math.Max(height, prevHeight))
            {
                blocks.Add(new PdfBlock(current));
                current = [];
            }

            current.Add(line);
            prevBottom = bottom;
            prevHeight = height;
        }

        if (current.Count > 0)
            blocks.Add(new PdfBlock(current));
        return blocks;
    }

    private static PdfWord ToWord(PdfPigWord word)
    {
        var letters = word.Letters;
        var fontName = word.FontName;
        if (string.IsNullOrEmpty(fontName) && letters.Count > 0)
            fontName = letters[0].FontName;

        var sizes = new List<double>(letters.Count);
        foreach (var letter in letters)
        {
            var size = letter.PointSize > 0 ? letter.PointSize : letter.FontSize;
            if (size > 0)
                sizes.Add(size);
        }

        sizes.Sort();
        var median = sizes.Count == 0 ? DefaultFontSize : sizes[sizes.Count / 2];

        var box = word.BoundingBox;
        return new PdfWord(
            word.Text,
            IsBold(fontName),
            IsItalic(fontName),
            PdfParagraphBuilder.NormalizeSize(median),
            box.Left, box.Right, box.Top, box.Bottom);
    }

    internal static bool IsBold(string? fontName) =>
        fontName is not null
        && (fontName.Contains("Bold", StringComparison.OrdinalIgnoreCase)
            || fontName.Contains("Black", StringComparison.OrdinalIgnoreCase)
            || fontName.Contains("Heavy", StringComparison.OrdinalIgnoreCase));

    internal static bool IsItalic(string? fontName) =>
        fontName is not null
        && (fontName.Contains("Italic", StringComparison.OrdinalIgnoreCase)
            || fontName.Contains("Oblique", StringComparison.OrdinalIgnoreCase));

    private static List<PdfImageModel> ExtractImages(Page page)
    {
        var result = new List<PdfImageModel>();
        try
        {
            foreach (var image in page.GetImages())
            {
                try
                {
                    var model = ToImage(image);
                    if (model is not null)
                        result.Add(model);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warn($"Skipped an image on page {page.Number}: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Could not read images on page {page.Number}: {ex.GetType().Name}: {ex.Message}");
        }

        // Top of the page first (PDF y axis points up).
        return result.OrderByDescending(i => i.Top).ToList();
    }

    private static PdfImageModel? ToImage(IPdfImage image)
    {
        var box = image.BoundingBox;
        var width = box.Width;
        var height = box.Height;
        if (width < 2 || height < 2 || double.IsNaN(width) || double.IsNaN(height))
            return null;

        if (image.TryGetPng(out var png) && png is { Length: > 0 })
            return new PdfImageModel(png, true, width, height, box.Top);

        var jpeg = TryGetJpeg(image);
        if (jpeg is not null)
            return new PdfImageModel(jpeg, false, width, height, box.Top);

        return null;
    }

    private static bool IsJpeg(byte[] b) => b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8;

    /// <summary>
    /// PdfPig cannot decode JPEG (DCT) images but hands out the stream bytes with the other filters still applied
    /// (e.g. ASCII85 + DCT). The wrapping filters are undone here so the JPEG can be embedded as it is.
    /// </summary>
    private static byte[]? TryGetJpeg(IPdfImage image)
    {
        var data = image.RawBytes.ToArray();
        if (IsJpeg(data))
            return data;

        var filters = new List<string>();
        var dictionary = image.ImageDictionary;
        if (!dictionary.Data.TryGetValue("Filter", out var filterToken) && !dictionary.Data.TryGetValue("F", out filterToken))
            return null;
        switch (filterToken)
        {
            case NameToken name:
                filters.Add(name.Data);
                break;
            case ArrayToken array:
                foreach (var item in array.Data)
                {
                    if (item is NameToken n)
                        filters.Add(n.Data);
                    else
                        return null;
                }
                break;
            default:
                return null;
        }

        if (filters.Count == 0 || filters[^1] is not ("DCTDecode" or "DCT"))
            return null;

        try
        {
            for (var i = 0; i < filters.Count - 1; i++)
            {
                switch (filters[i])
                {
                    case "ASCII85Decode" or "A85":
                        data = DecodeAscii85(data);
                        break;
                    case "ASCIIHexDecode" or "AHx":
                        data = DecodeAsciiHex(data);
                        break;
                    case "FlateDecode" or "Fl":
                        using (var input = new MemoryStream(data))
                        using (var z = new System.IO.Compression.ZLibStream(input, System.IO.Compression.CompressionMode.Decompress))
                        using (var output = new MemoryStream())
                        {
                            z.CopyTo(output);
                            data = output.ToArray();
                        }
                        break;
                    default:
                        return null;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Could not unwrap a JPEG image stream: {ex.GetType().Name}: {ex.Message}");
            return null;
        }

        return IsJpeg(data) ? data : null;
    }

    private static byte[] DecodeAsciiHex(byte[] input)
    {
        var result = new List<byte>(input.Length / 2);
        var high = -1;
        foreach (var c in input)
        {
            if (c == '>')
                break;
            int v;
            if (c >= '0' && c <= '9') v = c - '0';
            else if (c >= 'a' && c <= 'f') v = c - 'a' + 10;
            else if (c >= 'A' && c <= 'F') v = c - 'A' + 10;
            else continue;

            if (high < 0)
                high = v;
            else
            {
                result.Add((byte)((high << 4) | v));
                high = -1;
            }
        }

        if (high >= 0)
            result.Add((byte)(high << 4));
        return result.ToArray();
    }

    private static byte[] DecodeAscii85(byte[] input)
    {
        var result = new List<byte>(input.Length * 4 / 5);
        var group = new uint[5];
        var count = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c == '~')
                break;
            if (c is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0)
                continue;
            if (c == 'z' && count == 0)
            {
                result.AddRange(new byte[4]);
                continue;
            }
            if (c < '!' || c > 'u')
                throw new InvalidDataException("Invalid ASCII85 data.");

            group[count++] = (uint)(c - '!');
            if (count == 5)
            {
                AppendGroup(result, group, 4);
                count = 0;
            }
        }

        if (count > 1)
        {
            for (var k = count; k < 5; k++)
                group[k] = 84;
            AppendGroup(result, group, count - 1);
        }

        return result.ToArray();
    }

    private static void AppendGroup(List<byte> result, uint[] group, int bytes)
    {
        uint value = 0;
        for (var k = 0; k < 5; k++)
            value = unchecked(value * 85 + group[k]);
        var all = new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value };
        for (var k = 0; k < bytes; k++)
            result.Add(all[k]);
    }
}
