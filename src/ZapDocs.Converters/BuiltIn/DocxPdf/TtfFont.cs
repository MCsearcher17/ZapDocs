using System.Text;

namespace ZapDocs.Converters.BuiltIn.DocxPdf;

/// <summary>Minimal TrueType (glyf-based .ttf) parser: metrics, cmap lookup and the raw font program for embedding.</summary>
internal sealed class TtfFont
{
    private readonly byte[] _d;
    private readonly Dictionary<string, (int Off, int Len)> _tables = new();
    private readonly Dictionary<int, ushort> _glyphCache = new();
    private readonly int _cmapOffset;
    private readonly int _cmapFormat;
    private readonly int _hmtxOffset;
    private readonly int _numHMetrics;

    /// <summary>The whole font file.</summary>
    public byte[] Data => _d;
    public int UnitsPerEm { get; private set; } = 1000;
    public int Ascender { get; private set; }
    public int Descender { get; private set; }
    public int CapHeight { get; private set; }
    public int XMin { get; private set; }
    public int YMin { get; private set; }
    public int XMax { get; private set; }
    public int YMax { get; private set; }
    public double ItalicAngle { get; private set; }
    public string PostScriptName { get; private set; } = "ZapDocsFont";

    /// <summary>Loads a font; returns null for anything that is not a usable glyf-based TrueType font (e.g. .ttc, CFF).</summary>
    public static TtfFont? TryLoad(string path)
    {
        try
        {
            var d = File.ReadAllBytes(path);
            return Parse(d);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static TtfFont? Parse(byte[] d)
    {
        if (d.Length < 12) return null;
        var tag = U32(d, 0);
        if (tag != 0x00010000 && tag != 0x74727565) return null; // 'true'

        var tables = new Dictionary<string, (int, int)>();
        int n = U16(d, 4);
        for (var i = 0; i < n; i++)
        {
            var rec = 12 + 16 * i;
            if (rec + 16 > d.Length) break;
            var name = Encoding.ASCII.GetString(d, rec, 4);
            long off = U32(d, rec + 8);
            long len = U32(d, rec + 12);
            if (off + len > d.Length) continue;
            tables[name] = ((int)off, (int)len);
        }
        foreach (var req in new[] { "head", "hhea", "hmtx", "maxp", "cmap", "glyf", "loca" })
            if (!tables.ContainsKey(req)) return null;

        // cmap subtable selection
        var cm = tables["cmap"].Item1;
        int numSub = U16(d, cm + 2);
        var bestScore = 0;
        var bestOff = -1;
        var bestFmt = 0;
        for (var i = 0; i < numSub; i++)
        {
            var rec = cm + 4 + 8 * i;
            int pid = U16(d, rec);
            int eid = U16(d, rec + 2);
            long so = (long)cm + U32(d, rec + 4);
            if (so + 4 > d.Length) continue;
            int fmt = U16(d, (int)so);
            var score = 0;
            if (fmt == 12 && pid == 3 && eid == 10) score = 5;
            else if (fmt == 12 && pid == 0) score = 4;
            else if (fmt == 4 && pid == 3 && eid == 1) score = 3;
            else if (fmt == 4 && pid == 0) score = 2;
            if (score > bestScore) { bestScore = score; bestOff = (int)so; bestFmt = fmt; }
        }
        if (bestOff < 0) return null;

        var font = new TtfFont(d, bestOff, bestFmt, tables);
        return font.UnitsPerEm > 0 && font._numHMetrics > 0 ? font : null;
    }

    private TtfFont(byte[] data, int cmapOffset, int cmapFormat, Dictionary<string, (int, int)> tables)
    {
        _d = data;
        _cmapOffset = cmapOffset;
        _cmapFormat = cmapFormat;
        foreach (var kv in tables) _tables[kv.Key] = (kv.Value.Item1, kv.Value.Item2);

        var head = _tables["head"].Off;
        UnitsPerEm = U16(_d, head + 18);
        XMin = S16(_d, head + 36);
        YMin = S16(_d, head + 38);
        XMax = S16(_d, head + 40);
        YMax = S16(_d, head + 42);

        var hhea = _tables["hhea"].Off;
        Ascender = S16(_d, hhea + 4);
        Descender = S16(_d, hhea + 6);
        _numHMetrics = U16(_d, hhea + 34);
        _hmtxOffset = _tables["hmtx"].Off;

        CapHeight = (int)(Ascender * 0.8);
        if (_tables.TryGetValue("OS/2", out var os2) && os2.Len >= 90 && U16(_d, os2.Off) >= 2)
        {
            var ch = S16(_d, os2.Off + 88);
            if (ch > 0) CapHeight = ch;
        }

        if (_tables.TryGetValue("post", out var post) && post.Len >= 8)
            ItalicAngle = (int)U32(_d, post.Off + 4) / 65536.0;

        PostScriptName = ReadPostScriptName() ?? "ZapDocsFont";
    }

    // ---- lookups ------------------------------------------------------------------------------------------------

    /// <summary>Glyph id for a code point, 0 when the font has no glyph.</summary>
    public ushort GetGlyph(int codePoint)
    {
        lock (_glyphCache)
        {
            if (_glyphCache.TryGetValue(codePoint, out var g)) return g;
            g = _cmapFormat == 12 ? Lookup12(codePoint) : Lookup4(codePoint);
            _glyphCache[codePoint] = g;
            return g;
        }
    }

    /// <summary>Advance width of a glyph in font units.</summary>
    public int Advance(ushort glyph)
    {
        if (_numHMetrics <= 0) return 0;
        var idx = glyph < _numHMetrics ? glyph : _numHMetrics - 1;
        return U16(_d, _hmtxOffset + 4 * idx);
    }

    private ushort Lookup4(int cp)
    {
        if (cp > 0xFFFF) return 0;
        var t = _cmapOffset;
        int segX2 = U16(_d, t + 6);
        var segs = segX2 / 2;
        var endP = t + 14;
        var startP = t + 16 + segX2;
        var deltaP = t + 16 + 2 * segX2;
        var rangeP = t + 16 + 3 * segX2;
        for (var i = 0; i < segs; i++)
        {
            int end = U16(_d, endP + 2 * i);
            if (cp > end) continue;
            int start = U16(_d, startP + 2 * i);
            if (cp < start) return 0;
            int delta = U16(_d, deltaP + 2 * i);
            int ro = U16(_d, rangeP + 2 * i);
            if (ro == 0) return (ushort)((cp + delta) & 0xFFFF);
            var addr = rangeP + 2 * i + ro + 2 * (cp - start);
            if (addr + 2 > _d.Length) return 0;
            int g = U16(_d, addr);
            return g == 0 ? (ushort)0 : (ushort)((g + delta) & 0xFFFF);
        }
        return 0;
    }

    private ushort Lookup12(int cp)
    {
        var t = _cmapOffset;
        long groups = U32(_d, t + 12);
        long lo = 0, hi = groups - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            var g = t + 16 + (int)mid * 12;
            if (g + 12 > _d.Length) return 0;
            long start = U32(_d, g);
            long end = U32(_d, g + 4);
            if (cp < start) hi = mid - 1;
            else if (cp > end) lo = mid + 1;
            else
            {
                long gid = U32(_d, g + 8) + (cp - start);
                return gid is > 0 and <= 0xFFFF ? (ushort)gid : (ushort)0;
            }
        }
        return 0;
    }

    private string? ReadPostScriptName()
    {
        if (!_tables.TryGetValue("name", out var name) || name.Len < 6) return null;
        int count = U16(_d, name.Off + 2);
        int strOff = U16(_d, name.Off + 4);
        string? found = null;
        for (var i = 0; i < count; i++)
        {
            var rec = name.Off + 6 + 12 * i;
            if (rec + 12 > _d.Length) break;
            int platform = U16(_d, rec);
            int nameId = U16(_d, rec + 6);
            int len = U16(_d, rec + 8);
            int off = U16(_d, rec + 10);
            if (nameId != 6) continue;
            var s = name.Off + strOff + off;
            if (s + len > _d.Length) continue;
            if (platform == 3 || platform == 0) { found = Encoding.BigEndianUnicode.GetString(_d, s, len); break; }
            if (platform == 1 && found is null) found = Encoding.ASCII.GetString(_d, s, len);
        }
        if (found is null) return null;
        var sb = new StringBuilder();
        foreach (var c in found)
            if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_') sb.Append(c);
        return sb.Length == 0 ? null : sb.ToString();
    }

    // ---- big-endian helpers (out-of-range reads return 0) ------------------------------------------------------

    internal static int U16(byte[] d, int o) => o < 0 || o + 2 > d.Length ? 0 : (d[o] << 8) | d[o + 1];

    internal static int S16(byte[] d, int o) => (short)U16(d, o);

    internal static uint U32(byte[] d, int o) =>
        o < 0 || o + 4 > d.Length ? 0u : ((uint)d[o] << 24) | ((uint)d[o + 1] << 16) | ((uint)d[o + 2] << 8) | d[o + 3];
}
