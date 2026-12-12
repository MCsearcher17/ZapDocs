namespace ZapDocs.Converters.PdfStyle;

/// <summary>
/// Alignment engine: unique 8-symbol anchors → longest increasing chain → bounded LCS in the gaps (anchors with
/// shorter shingles for huge gaps) → per-segment search of unmatched DOCX text anywhere in the PDF → short
/// segments near their neighbours' position.
/// </summary>
internal sealed partial class AlignEngine
{
    private const int AnchorLength = 8;
    private const int MinAnchorLength = 4;
    private const long MaxCells = 400_000;
    private const int ChunkLength = 300;
    private const int Slack = 10;
    private const int ShortWindow = 400;
    private const int MaxShortSegments = 20_000;
    private const ulong HashBase = 1099511628211UL;

    private readonly int[] _p;
    private readonly int[] _d;
    private readonly int[] _seg;
    private readonly int[] _match;
    private readonly bool[] _used;
    private readonly CancellationToken _ct;
    private int[] _dp = [];

    public AlignEngine(IReadOnlyList<string> pdf, IReadOnlyList<string> docx, IReadOnlyList<int>? segmentIds, CancellationToken ct)
    {
        _ct = ct;
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        _p = Intern(pdf, ids);
        _d = Intern(docx, ids);
        _match = new int[_d.Length];
        Array.Fill(_match, -1);
        _used = new bool[_p.Length];
        _seg = new int[_d.Length];
        if (segmentIds != null)
        {
            for (var i = 0; i < _seg.Length; i++)
                _seg[i] = segmentIds[i];
        }
    }

    public int[] Run()
    {
        Fill(0, _d.Length, 0, _p.Length, AnchorLength);
        MatchSegments();
        MatchShortSegments();
        return _match;
    }

    private static int[] Intern(IReadOnlyList<string> items, Dictionary<string, int> ids)
    {
        var result = new int[items.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var n = GlyphAligner.Normalize(items[i]);
            if (!ids.TryGetValue(n, out var id))
            {
                id = ids.Count;
                ids[n] = id;
            }
            result[i] = id;
        }
        return result;
    }

    private void Set(int i, int j)
    {
        _match[i] = j;
        _used[j] = true;
    }

    // ---- pass 1: anchors and gaps -------------------------------------------------------------------------------

    /// <summary>Aligns docx [a,b) with pdf [c,d).</summary>
    private void Fill(int a, int b, int c, int d, int k)
    {
        _ct.ThrowIfCancellationRequested();

        while (a < b && c < d && _d[a] == _p[c] && !_used[c])
        {
            Set(a, c);
            a++;
            c++;
        }
        while (a < b && c < d && _d[b - 1] == _p[d - 1] && !_used[d - 1])
        {
            Set(b - 1, d - 1);
            b--;
            d--;
        }
        if (a >= b || c >= d)
            return;

        if ((long)(b - a) * (d - c) <= MaxCells)
        {
            CommitLcs(a, b, c, d, tight: false);
            return;
        }
        if (k < MinAnchorLength)
            return;

        MarkAnchors(a, b, c, d, k);

        var pi = a;
        var pj = c;
        for (var i = a; i <= b; i++)
        {
            int j;
            if (i == b)
                j = d;
            else if (_match[i] >= 0)
                j = _match[i];
            else
                continue;

            if (i > pi && j > pj)
            {
                var big = (long)(i - pi) * (j - pj) > MaxCells;
                Fill(pi, i, pj, j, big ? Math.Max(k - 2, MinAnchorLength - 1) : k);
            }
            pi = i + 1;
            pj = j + 1;
        }
    }

    private static ulong[] WindowHashes(int[] arr, int from, int to, int k)
    {
        var count = to - from - k + 1;
        if (count <= 0)
            return [];
        var res = new ulong[count];
        unchecked
        {
            ulong pow = 1;
            for (var q = 1; q < k; q++)
                pow *= HashBase;
            ulong h = 0;
            for (var q = 0; q < k; q++)
                h = h * HashBase + (ulong)(arr[from + q] + 1);
            res[0] = h;
            for (var i = 1; i < count; i++)
            {
                h -= (ulong)(arr[from + i - 1] + 1) * pow;
                h = h * HashBase + (ulong)(arr[from + i + k - 1] + 1);
                res[i] = h;
            }
        }
        return res;
    }

    private static Dictionary<ulong, int> UniqueWindows(ulong[] hashes, int offset)
    {
        var map = new Dictionary<ulong, int>(hashes.Length);
        for (var i = 0; i < hashes.Length; i++)
        {
            if (!map.TryAdd(hashes[i], offset + i))
                map[hashes[i]] = -1; // seen twice: not unique
        }
        return map;
    }

    private void MarkAnchors(int a, int b, int c, int d, int k)
    {
        if (b - a < k || d - c < k)
            return;

        var docMap = UniqueWindows(WindowHashes(_d, a, b, k), a);
        var pdfMap = UniqueWindows(WindowHashes(_p, c, d, k), c);

        var pairs = new List<(int I, int J)>();
        foreach (var kv in docMap)
        {
            if (kv.Value < 0 || !pdfMap.TryGetValue(kv.Key, out var pj) || pj < 0)
                continue;
            var same = true;
            for (var q = 0; q < k && same; q++)
                same = _d[kv.Value + q] == _p[pj + q];
            if (same)
                pairs.Add((kv.Value, pj));
        }
        if (pairs.Count == 0)
            return;

        pairs.Sort((x, y) => x.I.CompareTo(y.I));
        var lastI = a - 1;
        var lastJ = c - 1;
        foreach (var pair in LongestChain(pairs))
        {
            for (var q = 0; q < k; q++)
            {
                var ii = pair.I + q;
                var jj = pair.J + q;
                if (ii > lastI && jj > lastJ && !_used[jj] && _d[ii] == _p[jj])
                {
                    Set(ii, jj);
                    lastI = ii;
                    lastJ = jj;
                }
            }
        }
    }

    /// <summary>Longest chain of pairs with strictly increasing J (pairs are sorted by I).</summary>
    private static List<(int I, int J)> LongestChain(List<(int I, int J)> pairs)
    {
        var tails = new List<int>();
        var tailIdx = new List<int>();
        var prev = new int[pairs.Count];
        for (var k = 0; k < pairs.Count; k++)
        {
            var j = pairs[k].J;
            int lo = 0, hi = tails.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) >> 1;
                if (tails[mid] < j)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            prev[k] = lo > 0 ? tailIdx[lo - 1] : -1;
            if (lo == tails.Count)
            {
                tails.Add(j);
                tailIdx.Add(k);
            }
            else
            {
                tails[lo] = j;
                tailIdx[lo] = k;
            }
        }

        var chain = new List<(int I, int J)>();
        for (var k = tailIdx.Count > 0 ? tailIdx[^1] : -1; k >= 0; k = prev[k])
            chain.Add(pairs[k]);
        chain.Reverse();
        return chain;
    }

    // ---- bounded LCS ------------------------------------------------------------------------------------------

    private void CommitLcs(int a, int b, int c, int d, bool tight)
    {
        foreach (var (i, j) in Lcs(a, b, c, d, tight))
            Set(i, j);
    }

    /// <summary>
    /// Longest common subsequence of docx [a,b) and the unused part of pdf [c,d). Matched runs that are too short to be
    /// trusted (random hits between shuffled text) are dropped unless the window is tight.
    /// </summary>
    private List<(int I, int J)> Lcs(int a, int b, int c, int d, bool tight)
    {
        var n = b - a;
        var m = d - c;
        var w = m + 1;
        var need = (long)(n + 1) * w;
        if (need > int.MaxValue / 2)
            return [];
        if (_dp.Length < need)
            _dp = new int[need];
        var t = _dp;

        for (var j = 0; j <= m; j++)
            t[n * w + j] = 0;
        for (var i = 0; i <= n; i++)
            t[i * w + m] = 0;
        for (var i = n - 1; i >= 0; i--)
        {
            var di = _d[a + i];
            for (var j = m - 1; j >= 0; j--)
            {
                var best = t[(i + 1) * w + j];
                var right = t[i * w + j + 1];
                if (right > best)
                    best = right;
                if (di == _p[c + j] && !_used[c + j])
                {
                    var diag = t[(i + 1) * w + j + 1] + 1;
                    if (diag > best)
                        best = diag;
                }
                t[i * w + j] = best;
            }
        }

        var blocks = new List<List<(int I, int J)>>();
        var cur = new List<(int I, int J)>();
        var x = 0;
        var y = 0;
        while (x < n && y < m)
        {
            if (_d[a + x] == _p[c + y] && !_used[c + y] && t[x * w + y] == t[(x + 1) * w + y + 1] + 1)
            {
                cur.Add((a + x, c + y));
                x++;
                y++;
            }
            else
            {
                if (cur.Count > 0)
                {
                    blocks.Add(cur);
                    cur = [];
                }
                if (t[(x + 1) * w + y] >= t[x * w + y + 1])
                    x++;
                else
                    y++;
            }
        }
        if (cur.Count > 0)
            blocks.Add(cur);

        var small = n <= 12 && m <= 12;
        var result = new List<(int I, int J)>();
        foreach (var block in blocks)
        {
            var keep = tight ? block.Count >= 2 || blocks.Count == 1
                : block.Count >= 4 || small || (blocks.Count == 1 && block.Count >= 2);
            if (keep)
                result.AddRange(block);
        }
        return result;
    }
}
