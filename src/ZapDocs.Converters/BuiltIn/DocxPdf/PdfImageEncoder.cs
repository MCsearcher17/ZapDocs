using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace ZapDocs.Converters.BuiltIn.DocxPdf;

/// <summary>Image data in a form that can be written as a PDF image XObject.</summary>
internal sealed class PdfImageData
{
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>PDF colour space object text, e.g. "/DeviceRGB".</summary>
    public string ColorSpace { get; init; } = "/DeviceRGB";
    public int BitsPerComponent { get; init; } = 8;
    /// <summary>"/DCTDecode" or "/FlateDecode".</summary>
    public string Filter { get; init; } = "/FlateDecode";
    public string? DecodeParms { get; init; }
    public string? Decode { get; init; }
    public byte[] Data { get; init; } = Array.Empty<byte>();
}

/// <summary>Turns JPEG and PNG bytes into <see cref="PdfImageData"/>. Returns null when the image cannot be embedded.</summary>
internal static class PdfImageEncoder
{
    private const long MaxPixels = 50_000_000;

    public static PdfImageData? TryEncode(byte[] bytes, string contentType)
    {
        try
        {
            return contentType == "image/jpeg" ? EncodeJpeg(bytes) : contentType == "image/png" ? EncodePng(bytes) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- JPEG ---------------------------------------------------------------------------------------------------

    private static PdfImageData? EncodeJpeg(byte[] b)
    {
        if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return null;
        var i = 2;
        while (i + 4 <= b.Length)
        {
            if (b[i] != 0xFF) { i++; continue; }
            int m = b[i + 1];
            if (m == 0xFF) { i++; continue; }
            if (m == 0xD8 || m == 0x01 || (m >= 0xD0 && m <= 0xD7)) { i += 2; continue; }
            if (m == 0xD9 || m == 0xDA) return null;
            int len = (b[i + 2] << 8) | b[i + 3];
            if (m == 0xC0 || m == 0xC1 || m == 0xC2)
            {
                if (i + 10 > b.Length || b[i + 4] != 8) return null;
                int h = (b[i + 5] << 8) | b[i + 6];
                int w = (b[i + 7] << 8) | b[i + 8];
                int comps = b[i + 9];
                if (w <= 0 || h <= 0) return null;
                string cs;
                string? decode = null;
                if (comps == 1) cs = "/DeviceGray";
                else if (comps == 3) cs = "/DeviceRGB";
                else if (comps == 4) { cs = "/DeviceCMYK"; decode = "[1 0 1 0 1 0 1 0]"; }
                else return null;
                return new PdfImageData { Width = w, Height = h, ColorSpace = cs, Filter = "/DCTDecode", Decode = decode, Data = b };
            }
            if (len < 2) return null;
            i += 2 + len;
        }
        return null;
    }

    // ---- PNG ----------------------------------------------------------------------------------------------------

    private static PdfImageData? EncodePng(byte[] b)
    {
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (b.Length < 33) return null;
        for (var k = 0; k < 8; k++) if (b[k] != sig[k]) return null;

        int w = 0, h = 0, depth = 0, colorType = -1, interlace = 0;
        byte[]? palette = null;
        using var idat = new MemoryStream();
        var pos = 8;
        while (pos + 8 <= b.Length)
        {
            var len = (int)TtfFont.U32(b, pos);
            var type = Encoding.ASCII.GetString(b, pos + 4, 4);
            var dataPos = pos + 8;
            if (len < 0 || dataPos + len > b.Length) break;
            switch (type)
            {
                case "IHDR":
                    w = (int)TtfFont.U32(b, dataPos);
                    h = (int)TtfFont.U32(b, dataPos + 4);
                    depth = b[dataPos + 8];
                    colorType = b[dataPos + 9];
                    interlace = b[dataPos + 12];
                    break;
                case "PLTE":
                    palette = new byte[len];
                    Array.Copy(b, dataPos, palette, 0, len);
                    break;
                case "IDAT":
                    idat.Write(b, dataPos, len);
                    break;
            }
            if (type == "IEND") break;
            pos = dataPos + len + 4;
        }
        if (w <= 0 || h <= 0 || colorType < 0 || interlace != 0 || idat.Length == 0) return null;
        if ((long)w * h > MaxPixels) return null;
        var data = idat.ToArray();

        switch (colorType)
        {
            case 0 when depth is 1 or 2 or 4 or 8 or 16:
                return Predicted(w, h, "/DeviceGray", 1, depth, data);
            case 2 when depth is 8 or 16:
                return Predicted(w, h, "/DeviceRGB", 3, depth, data);
            case 3 when depth is 1 or 2 or 4 or 8 && palette is { Length: >= 3 }:
            {
                var count = Math.Min(256, palette.Length / 3);
                var hex = new StringBuilder();
                for (var k = 0; k < count * 3; k++) hex.Append(palette[k].ToString("X2", CultureInfo.InvariantCulture));
                var cs = $"[/Indexed /DeviceRGB {(count - 1).ToString(CultureInfo.InvariantCulture)} <{hex}>]";
                return Predicted(w, h, cs, 1, depth, data);
            }
            case 4 when depth == 8:
                return FromAlpha(w, h, 2, data);
            case 6 when depth == 8:
                return FromAlpha(w, h, 4, data);
            default:
                return null;
        }
    }

    private static PdfImageData Predicted(int w, int h, string colorSpace, int colors, int depth, byte[] zlibData) => new()
    {
        Width = w,
        Height = h,
        ColorSpace = colorSpace,
        BitsPerComponent = depth,
        Filter = "/FlateDecode",
        DecodeParms = $"<< /Predictor 15 /Colors {colors.ToString(CultureInfo.InvariantCulture)} " +
                      $"/BitsPerComponent {depth.ToString(CultureInfo.InvariantCulture)} /Columns {w.ToString(CultureInfo.InvariantCulture)} >>",
        Data = zlibData,
    };

    /// <summary>Decodes 8-bit gray+alpha / RGBA, flattens the alpha onto white and re-compresses without predictor.</summary>
    private static PdfImageData? FromAlpha(int w, int h, int channels, byte[] zlibData)
    {
        var stride = w * channels;
        var raw = new byte[(long)(stride + 1) * h];
        using (var ms = new MemoryStream(zlibData))
        using (var z = new ZLibStream(ms, CompressionMode.Decompress))
            z.ReadExactly(raw, 0, raw.Length);

        for (var y = 0; y < h; y++)
        {
            var row = y * (stride + 1);
            var o = row + 1;
            var prev = o - (stride + 1);
            int ft = raw[row];
            for (var x = 0; x < stride; x++)
            {
                int a = x >= channels ? raw[o + x - channels] : 0;
                int up = y > 0 ? raw[prev + x] : 0;
                int c = x >= channels && y > 0 ? raw[prev + x - channels] : 0;
                int add = ft switch
                {
                    0 => 0,
                    1 => a,
                    2 => up,
                    3 => (a + up) >> 1,
                    4 => Paeth(a, up, c),
                    _ => 0,
                };
                raw[o + x] = (byte)(raw[o + x] + add);
            }
        }

        var colorComps = channels - 1;
        var outBytes = new byte[(long)w * h * colorComps];
        var p = 0;
        for (var y = 0; y < h; y++)
        {
            var o = y * (stride + 1) + 1;
            for (var x = 0; x < w; x++)
            {
                int alpha = raw[o + x * channels + colorComps];
                for (var c = 0; c < colorComps; c++)
                {
                    int v = raw[o + x * channels + c];
                    outBytes[p++] = (byte)((v * alpha + 255 * (255 - alpha) + 127) / 255);
                }
            }
        }

        return new PdfImageData
        {
            Width = w,
            Height = h,
            ColorSpace = colorComps == 1 ? "/DeviceGray" : "/DeviceRGB",
            Filter = "/FlateDecode",
            Data = PdfDocumentWriter.Deflate(outBytes),
        };
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }
}
