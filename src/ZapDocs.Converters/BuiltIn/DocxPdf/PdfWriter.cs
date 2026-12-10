using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace ZapDocs.Converters.BuiltIn.DocxPdf;

/// <summary>Invariant-culture number formatting for PDF content.</summary>
internal static class PdfNum
{
    public static string F(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return "0";
        var r = Math.Round(v, 2);
        if (r == 0) return "0";
        return r.ToString("0.##", CultureInfo.InvariantCulture);
    }
}

/// <summary>A font used in the document; records which glyphs were drawn (for /W and ToUnicode).</summary>
internal sealed class PdfFontResource
{
    public PdfFontResource(string name, TtfFont font)
    {
        Name = name;
        Font = font;
    }

    public string Name { get; }
    public TtfFont Font { get; }

    /// <summary>glyph id → first code point seen for it.</summary>
    public Dictionary<ushort, int> Used { get; } = new();

    /// <summary>Encodes text as a hex string of 2-byte glyph ids (without the angle brackets).</summary>
    public string Encode(string text)
    {
        var sb = new StringBuilder(text.Length * 4);
        foreach (var rune in text.EnumerateRunes())
        {
            var gid = Font.GetGlyph(rune.Value);
            Used.TryAdd(gid, rune.Value);
            sb.Append(gid.ToString("X4", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }
}

/// <summary>An image XObject whose bytes are already in a PDF-compatible encoding.</summary>
internal sealed class PdfImageResource
{
    public PdfImageResource(string name, PdfImageData data)
    {
        Name = name;
        Data = data;
    }

    public string Name { get; }
    public PdfImageData Data { get; }
}

/// <summary>Content of one page; coordinates have their origin at the bottom-left corner.</summary>
internal sealed class PdfPageBuilder
{
    private readonly StringBuilder _sb = new();

    public PdfPageBuilder(double width, double height)
    {
        Width = width;
        Height = height;
    }

    public double Width { get; }
    public double Height { get; }

    internal string Content => _sb.ToString();

    public void Text(PdfFontResource font, double size, double x, double y, string text)
    {
        if (text.Length == 0) return;
        _sb.Append("BT /").Append(font.Name).Append(' ').Append(PdfNum.F(size)).Append(" Tf ")
           .Append(PdfNum.F(x)).Append(' ').Append(PdfNum.F(y)).Append(" Td <").Append(font.Encode(text)).Append("> Tj ET\n");
    }

    public void Line(double x1, double y1, double x2, double y2, double lineWidth)
    {
        _sb.Append("q 0 G ").Append(PdfNum.F(lineWidth)).Append(" w ")
           .Append(PdfNum.F(x1)).Append(' ').Append(PdfNum.F(y1)).Append(" m ")
           .Append(PdfNum.F(x2)).Append(' ').Append(PdfNum.F(y2)).Append(" l S Q\n");
    }

    public void StrokeRect(double x, double y, double w, double h, double lineWidth)
    {
        _sb.Append("q 0 G ").Append(PdfNum.F(lineWidth)).Append(" w ")
           .Append(PdfNum.F(x)).Append(' ').Append(PdfNum.F(y)).Append(' ')
           .Append(PdfNum.F(w)).Append(' ').Append(PdfNum.F(h)).Append(" re S Q\n");
    }

    public void FillRect(double x, double y, double w, double h, double gray)
    {
        _sb.Append("q ").Append(PdfNum.F(gray)).Append(" g ")
           .Append(PdfNum.F(x)).Append(' ').Append(PdfNum.F(y)).Append(' ')
           .Append(PdfNum.F(w)).Append(' ').Append(PdfNum.F(h)).Append(" re f Q\n");
    }

    public void Image(PdfImageResource image, double x, double y, double w, double h)
    {
        _sb.Append("q ").Append(PdfNum.F(w)).Append(" 0 0 ").Append(PdfNum.F(h)).Append(' ')
           .Append(PdfNum.F(x)).Append(' ').Append(PdfNum.F(y)).Append(" cm /").Append(image.Name).Append(" Do Q\n");
    }
}

/// <summary>Collects pages, fonts and images and writes a PDF 1.7 file with Type0/Identity-H embedded TrueType fonts.</summary>
internal sealed class PdfDocumentWriter
{
    private readonly List<PdfFontResource> _fonts = new();
    private readonly Dictionary<TtfFont, PdfFontResource> _fontMap = new();
    private readonly List<PdfImageResource> _images = new();
    private readonly List<PdfPageBuilder> _pages = new();

    public int PageCount => _pages.Count;

    public PdfFontResource GetFont(TtfFont font)
    {
        if (_fontMap.TryGetValue(font, out var existing)) return existing;
        var res = new PdfFontResource("F" + (_fonts.Count + 1).ToString(CultureInfo.InvariantCulture), font);
        _fonts.Add(res);
        _fontMap[font] = res;
        return res;
    }

    public PdfImageResource AddImage(PdfImageData data)
    {
        var res = new PdfImageResource("Im" + (_images.Count + 1).ToString(CultureInfo.InvariantCulture), data);
        _images.Add(res);
        return res;
    }

    public PdfPageBuilder AddPage(double width, double height)
    {
        var p = new PdfPageBuilder(width, height);
        _pages.Add(p);
        return p;
    }

    /// <summary>Writes the file (always creates/overwrites <paramref name="path"/>).</summary>
    public void Save(string path)
    {
        if (_pages.Count == 0) AddPage(595.3, 841.9);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var o = new PdfOut(fs);

        // object numbering
        const int catalogId = 1, pagesId = 2, infoId = 3, resourcesId = 4;
        var next = 5;
        var fontBase = new int[_fonts.Count];
        for (var i = 0; i < _fonts.Count; i++) { fontBase[i] = next; next += 5; }
        var imageIds = new int[_images.Count];
        for (var i = 0; i < _images.Count; i++) imageIds[i] = next++;
        var pageIds = new int[_pages.Count];
        for (var i = 0; i < _pages.Count; i++) { pageIds[i] = next; next += 2; }
        var objectCount = next; // ids 1..next-1, plus object 0

        var offsets = new long[objectCount];

        o.Write(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x37, 0x0A, 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A });

        Begin(o, offsets, catalogId);
        o.Ascii($"<< /Type /Catalog /Pages {pagesId} 0 R >>\n");
        End(o);

        Begin(o, offsets, pagesId);
        var kids = new StringBuilder();
        foreach (var id in pageIds) kids.Append(id.ToString(CultureInfo.InvariantCulture)).Append(" 0 R ");
        o.Ascii($"<< /Type /Pages /Kids [ {kids}] /Count {_pages.Count.ToString(CultureInfo.InvariantCulture)} >>\n");
        End(o);

        Begin(o, offsets, infoId);
        o.Ascii("<< /Producer (ZapDocs) /Creator (ZapDocs) >>\n");
        End(o);

        Begin(o, offsets, resourcesId);
        var res = new StringBuilder("<< /Font << ");
        for (var i = 0; i < _fonts.Count; i++)
            res.Append('/').Append(_fonts[i].Name).Append(' ').Append(fontBase[i].ToString(CultureInfo.InvariantCulture)).Append(" 0 R ");
        res.Append(">> ");
        if (_images.Count > 0)
        {
            res.Append("/XObject << ");
            for (var i = 0; i < _images.Count; i++)
                res.Append('/').Append(_images[i].Name).Append(' ').Append(imageIds[i].ToString(CultureInfo.InvariantCulture)).Append(" 0 R ");
            res.Append(">> ");
        }
        res.Append(">>\n");
        o.Ascii(res.ToString());
        End(o);

        for (var i = 0; i < _fonts.Count; i++) WriteFont(o, offsets, _fonts[i], fontBase[i]);

        for (var i = 0; i < _images.Count; i++)
        {
            var d = _images[i].Data;
            Begin(o, offsets, imageIds[i]);
            var dict = new StringBuilder("/Type /XObject /Subtype /Image");
            dict.Append(" /Width ").Append(d.Width.ToString(CultureInfo.InvariantCulture));
            dict.Append(" /Height ").Append(d.Height.ToString(CultureInfo.InvariantCulture));
            dict.Append(" /ColorSpace ").Append(d.ColorSpace);
            dict.Append(" /BitsPerComponent ").Append(d.BitsPerComponent.ToString(CultureInfo.InvariantCulture));
            dict.Append(" /Filter ").Append(d.Filter);
            if (d.DecodeParms is not null) dict.Append(" /DecodeParms ").Append(d.DecodeParms);
            if (d.Decode is not null) dict.Append(" /Decode ").Append(d.Decode);
            WriteStream(o, dict.ToString(), d.Data);
            End(o);
        }

        for (var i = 0; i < _pages.Count; i++)
        {
            var page = _pages[i];
            var pageId = pageIds[i];
            Begin(o, offsets, pageId);
            o.Ascii($"<< /Type /Page /Parent {pagesId} 0 R /MediaBox [0 0 {PdfNum.F(page.Width)} {PdfNum.F(page.Height)}] " +
                    $"/Resources {resourcesId} 0 R /Contents {(pageId + 1).ToString(CultureInfo.InvariantCulture)} 0 R >>\n");
            End(o);

            Begin(o, offsets, pageId + 1);
            WriteStream(o, "/Filter /FlateDecode", Deflate(Encoding.ASCII.GetBytes(page.Content)));
            End(o);
        }

        var xrefPos = o.Position;
        o.Ascii($"xref\n0 {objectCount.ToString(CultureInfo.InvariantCulture)}\n");
        o.Ascii("0000000000 65535 f \n");
        for (var id = 1; id < objectCount; id++)
            o.Ascii(offsets[id].ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        o.Ascii($"trailer\n<< /Size {objectCount.ToString(CultureInfo.InvariantCulture)} /Root {catalogId} 0 R /Info {infoId} 0 R >>\n");
        o.Ascii($"startxref\n{xrefPos.ToString(CultureInfo.InvariantCulture)}\n%%EOF\n");
        o.Flush();
    }

    private static void Begin(PdfOut o, long[] offsets, int id)
    {
        offsets[id] = o.Position;
        o.Ascii(id.ToString(CultureInfo.InvariantCulture) + " 0 obj\n");
    }

    private static void End(PdfOut o) => o.Ascii("endobj\n");

    private static void WriteStream(PdfOut o, string dictEntries, byte[] data)
    {
        o.Ascii($"<< {dictEntries} /Length {data.Length.ToString(CultureInfo.InvariantCulture)} >>\nstream\n");
        o.Write(data);
        o.Ascii("\nendstream\n");
    }

    internal static byte[] Deflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, true))
            z.Write(data, 0, data.Length);
        return ms.ToArray();
    }

    private static int Scale(int v, int upem) => (int)Math.Round(v * 1000.0 / upem);

    private static void WriteFont(PdfOut o, long[] offsets, PdfFontResource fr, int baseId)
    {
        var f = fr.Font;
        var upem = f.UnitsPerEm;
        var type0 = baseId;
        var cid = baseId + 1;
        var desc = baseId + 2;
        var file = baseId + 3;
        var toUni = baseId + 4;
        var psName = f.PostScriptName;

        Begin(o, offsets, type0);
        o.Ascii($"<< /Type /Font /Subtype /Type0 /BaseFont /{psName} /Encoding /Identity-H " +
                $"/DescendantFonts [ {cid.ToString(CultureInfo.InvariantCulture)} 0 R ] /ToUnicode {toUni.ToString(CultureInfo.InvariantCulture)} 0 R >>\n");
        End(o);

        var w = new StringBuilder();
        foreach (var gid in fr.Used.Keys.OrderBy(g => g))
            w.Append(gid.ToString(CultureInfo.InvariantCulture)).Append(" [")
             .Append(Scale(f.Advance(gid), upem).ToString(CultureInfo.InvariantCulture)).Append("] ");

        Begin(o, offsets, cid);
        o.Ascii($"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{psName} " +
                "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
                $"/FontDescriptor {desc.ToString(CultureInfo.InvariantCulture)} 0 R /DW 1000 /W [ {w}] /CIDToGIDMap /Identity >>\n");
        End(o);

        var flags = 32 + (f.ItalicAngle != 0 ? 64 : 0);
        Begin(o, offsets, desc);
        o.Ascii($"<< /Type /FontDescriptor /FontName /{psName} /Flags {flags.ToString(CultureInfo.InvariantCulture)} " +
                $"/FontBBox [ {Scale(f.XMin, upem).ToString(CultureInfo.InvariantCulture)} {Scale(f.YMin, upem).ToString(CultureInfo.InvariantCulture)} " +
                $"{Scale(f.XMax, upem).ToString(CultureInfo.InvariantCulture)} {Scale(f.YMax, upem).ToString(CultureInfo.InvariantCulture)} ] " +
                $"/ItalicAngle {PdfNum.F(f.ItalicAngle)} /Ascent {Scale(f.Ascender, upem).ToString(CultureInfo.InvariantCulture)} " +
                $"/Descent {Scale(f.Descender, upem).ToString(CultureInfo.InvariantCulture)} /CapHeight {Scale(f.CapHeight, upem).ToString(CultureInfo.InvariantCulture)} " +
                $"/StemV 80 /FontFile2 {file.ToString(CultureInfo.InvariantCulture)} 0 R >>\n");
        End(o);

        Begin(o, offsets, file);
        WriteStream(o, $"/Length1 {f.Data.Length.ToString(CultureInfo.InvariantCulture)} /Filter /FlateDecode", Deflate(f.Data));
        End(o);

        Begin(o, offsets, toUni);
        WriteStream(o, "/Filter /FlateDecode", Deflate(Encoding.ASCII.GetBytes(BuildToUnicode(fr))));
        End(o);
    }

    private static string BuildToUnicode(PdfFontResource fr)
    {
        var sb = new StringBuilder();
        sb.Append("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n");
        sb.Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n");
        sb.Append("/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n");
        sb.Append("1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
        var entries = fr.Used.OrderBy(k => k.Key).ToList();
        for (var i = 0; i < entries.Count; i += 100)
        {
            var chunk = entries.Skip(i).Take(100).ToList();
            sb.Append(chunk.Count.ToString(CultureInfo.InvariantCulture)).Append(" beginbfchar\n");
            foreach (var (gid, cp) in chunk)
            {
                sb.Append('<').Append(gid.ToString("X4", CultureInfo.InvariantCulture)).Append("> <");
                foreach (var ch in char.ConvertFromUtf32(IsValidScalar(cp) ? cp : 0xFFFD))
                    sb.Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
                sb.Append(">\n");
            }
            sb.Append("endbfchar\n");
        }
        sb.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return sb.ToString();
    }

    private static bool IsValidScalar(int cp) => cp is >= 0 and <= 0x10FFFF && cp is not (>= 0xD800 and <= 0xDFFF);

    /// <summary>Stream wrapper that tracks the number of bytes written.</summary>
    private sealed class PdfOut : IDisposable
    {
        private readonly Stream _s;

        public PdfOut(Stream s) { _s = s; }

        public long Position { get; private set; }

        public void Write(byte[] data)
        {
            _s.Write(data, 0, data.Length);
            Position += data.Length;
        }

        public void Ascii(string text) => Write(Encoding.ASCII.GetBytes(text));

        public void Flush() => _s.Flush();

        public void Dispose() { }
    }
}
