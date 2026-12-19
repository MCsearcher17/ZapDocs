using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Tokens;
using ZapDocs.Core;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Extracts the images of a PDF page (PNG, or JPEG streams with their wrapping filters undone).</summary>
internal static class PdfImageExtractor
{
    public static List<PdfImageModel> Extract(Page page)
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
            return new PdfImageModel(png, true, width, height, box.Top, box.Left);

        var jpeg = TryGetJpeg(image);
        if (jpeg is not null)
            return new PdfImageModel(jpeg, false, width, height, box.Top, box.Left);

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
