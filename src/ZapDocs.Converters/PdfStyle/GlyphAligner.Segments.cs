namespace ZapDocs.Converters.PdfStyle;

/// <summary>Second and third alignment pass: unmatched DOCX segments are searched in the whole PDF / near their neighbours.</summary>
internal sealed partial class AlignEngine
{
    // ---- pass 2: unmatched segments anywhere in the PDF ------------------------------------------------------

    private List<(int Start, int End)> UnmatchedSegments()
    {
        var list = new List<(int Start, int End)>();
        var i = 0;
        while (i < _d.Length)
        {
            if (_match[i] >= 0)
            {
                i++;
                continue;
            }
            var j = i + 1;
            while (j < _d.Length && _match[j] < 0 && _seg[j] == _seg[i])
                j++;
            list.Add((i, j));
            i = j;
        }
        return list;
    }

    private static ulong Gram(int[] arr, int i)
    {
        ulong h = 0;
        unchecked
        {
            for (var q = 0; q < MinAnchorLength; q++)
                h = h * HashBase + (ulong)(arr[i + q] + 1);
        }
        return h;
    }

    private void MatchSegments()
    {
        var segments = UnmatchedSegments().Where(s => s.End - s.Start >= MinAnchorLength).ToList();
        if (segments.Count == 0 || _p.Length < MinAnchorLength)
            return;

        var index = new Dictionary<ulong, List<int>>();
        for (var j = 0; j + MinAnchorLength <= _p.Length; j++)
        {
            if (_used[j])
                continue;
            var h = Gram(_p, j);
            if (!index.TryGetValue(h, out var list))
            {
                list = [];
                index[h] = list;
            }
            if (list.Count < 48)
                list.Add(j);
        }

        foreach (var (start, end) in segments)
        {
            for (var a = start; a < end; a += ChunkLength)
            {
                _ct.ThrowIfCancellationRequested();
                var b = Math.Min(end, a + ChunkLength);
                if (b - a < MinAnchorLength)
                    break;
                PlaceChunk(index, a, b);
            }
        }
    }

    private void PlaceChunk(Dictionary<ulong, List<int>> index, int a, int b)
    {
        var votes = new Dictionary<int, int>();
        for (var o = a; o + MinAnchorLength <= b; o++)
        {
            if (!index.TryGetValue(Gram(_d, o), out var list))
                continue;
            foreach (var p in list)
            {
                if (_used[p])
                    continue;
                var diag = p - (o - a);
                votes.TryGetValue(diag, out var v);
                votes[diag] = v + 1;
            }
        }
        if (votes.Count == 0)
            return;

        var bestDiag = 0;
        var bestVotes = -1;
        foreach (var kv in votes)
        {
            if (kv.Value > bestVotes || (kv.Value == bestVotes && kv.Key < bestDiag))
            {
                bestVotes = kv.Value;
                bestDiag = kv.Key;
            }
        }

        var len = b - a;
        var lo = Math.Max(0, bestDiag - Slack);
        var hi = Math.Min(_p.Length, bestDiag + len + Slack);
        if (hi <= lo)
            return;

        var pairs = Lcs(a, b, lo, hi, tight: true);
        if (pairs.Count < 0.6 * len)
            return;
        foreach (var (i, j) in pairs)
            Set(i, j);
    }

    // ---- pass 3: short segments near their neighbours -------------------------------------------------------------

    private int EstimateStart(int a, int b)
    {
        for (var q = a - 1; q >= 0 && a - q <= 2000; q--)
        {
            if (_match[q] >= 0)
                return _match[q] + (a - q);
        }
        for (var q = b; q < _d.Length && q - b <= 2000; q++)
        {
            if (_match[q] >= 0)
                return _match[q] - (q - a);
        }
        return -1;
    }

    private void MatchShortSegments()
    {
        var budget = MaxShortSegments;
        foreach (var (a, b) in UnmatchedSegments())
        {
            if (b - a >= MinAnchorLength)
                continue;
            if (budget-- <= 0)
                break;
            if ((budget & 255) == 0)
                _ct.ThrowIfCancellationRequested();

            var est = EstimateStart(a, b);
            if (est < 0)
                continue;

            var len = b - a;
            var lo = Math.Max(0, est - ShortWindow);
            var hi = Math.Min(_p.Length - len, est + ShortWindow);
            var best = -1;
            for (var p = lo; p <= hi; p++)
            {
                var ok = true;
                for (var q = 0; q < len && ok; q++)
                    ok = _p[p + q] == _d[a + q] && !_used[p + q];
                if (ok && (best < 0 || Math.Abs(p - est) < Math.Abs(best - est)))
                    best = p;
            }
            if (best < 0)
                continue;
            for (var q = 0; q < len; q++)
                Set(a + q, best + q);
        }
    }
}
