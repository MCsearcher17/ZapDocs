using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Wordprocessing;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Resolves list markers from numbering.xml and keeps the running counters.</summary>
internal sealed class DocxNumbering
{
    private sealed record LevelDef(string Format, string? Text, int Start);

    private static readonly Regex Placeholder = new("%([1-9])", RegexOptions.CultureInvariant);

    private readonly Dictionary<int, int> _numToAbstract = new();
    private readonly Dictionary<int, Dictionary<int, LevelDef>> _abstract = new();
    private readonly Dictionary<int, string> _styleLinks = new();
    private readonly Dictionary<(int Num, int Level), int> _startOverrides = new();
    private readonly Dictionary<(int Num, int Level), LevelDef> _levelOverrides = new();
    private readonly HashSet<(int Num, int Level)> _overrideApplied = new();
    private readonly Dictionary<(int Abs, int Level), int> _counters = new();
    private readonly Func<string, int?>? _styleNumId;

    /// <param name="numbering">The numbering part's root, or null.</param>
    /// <param name="styleNumId">Returns the numId of a paragraph style; resolves &lt;w:numStyleLink&gt;.</param>
    public DocxNumbering(Numbering? numbering, Func<string, int?>? styleNumId = null)
    {
        _styleNumId = styleNumId;
        if (numbering is null) return;
        try
        {
            foreach (var a in numbering.Elements<AbstractNum>())
            {
                int? id = a.AbstractNumberId?.Value;
                if (id is null) continue;
                var levels = new Dictionary<int, LevelDef>();
                foreach (var l in a.Elements<Level>())
                {
                    int? idx = l.LevelIndex?.Value;
                    if (idx is null) continue;
                    levels[idx.Value] = ReadLevel(l);
                }
                _abstract[id.Value] = levels;
                var link = a.GetFirstChild<NumberingStyleLink>()?.Val?.Value;
                if (!string.IsNullOrEmpty(link)) _styleLinks[id.Value] = link;
            }

            foreach (var n in numbering.Elements<NumberingInstance>())
            {
                int? numId = n.NumberID?.Value;
                int? absId = n.AbstractNumId?.Val?.Value;
                if (numId is null || absId is null) continue;
                _numToAbstract[numId.Value] = absId.Value;
                foreach (var o in n.Elements<LevelOverride>())
                {
                    int? lvl = o.LevelIndex?.Value;
                    if (lvl is null) continue;
                    int? st = o.StartOverrideNumberingValue?.Val?.Value;
                    if (st is not null) _startOverrides[(numId.Value, lvl.Value)] = st.Value;
                    var def = o.GetFirstChild<Level>();
                    if (def is not null) _levelOverrides[(numId.Value, lvl.Value)] = ReadLevel(def);
                }
            }
        }
        catch (Exception)
        {
            // Odd numbering part: whatever was read is used, the rest falls back to bullets.
        }
    }

    private static LevelDef ReadLevel(Level l) => new(
        l.NumberingFormat?.Val?.InnerText ?? "decimal",
        l.LevelText?.Val?.Value,
        l.StartNumberingValue?.Val?.Value ?? 1);

    /// <summary>
    /// Advances the counter for (numId, level) and returns the list info; null when numId is 0 or less.
    /// Like Word, all w:num instances of one abstract list share their counters, unless a w:startOverride restarts them.
    /// </summary>
    public DocListInfo? Next(int numId, int level)
    {
        if (numId <= 0) return null;
        if (level < 0) level = 0;
        if (level > 8) level = 8;
        try
        {
            if (!_numToAbstract.TryGetValue(numId, out var absId)) return Bullet(level);
            absId = FollowStyleLink(absId);
            if (!_abstract.TryGetValue(absId, out var levels)) return Bullet(level);
            var def = LevelOf(numId, levels, level);
            if (def is null) return Bullet(level);

            if (def.Format == "bullet") return Bullet(level);
            if (def.Format == "none") return new DocListInfo(DocListKind.Bullet, level, string.Empty);

            if (_startOverrides.TryGetValue((numId, level), out var restart) && _overrideApplied.Add((numId, level)))
                _counters[(absId, level)] = restart;
            else
                _counters[(absId, level)] = _counters.TryGetValue((absId, level), out var cur) ? cur + 1 : StartOf(numId, level, def);
            foreach (var key in _counters.Keys.Where(k => k.Abs == absId && k.Level > level).ToList())
                _counters.Remove(key);

            var text = def.Text ?? $"%{level + 1}.";
            var marker = Placeholder.Replace(text, m =>
            {
                var refLevel = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) - 1;
                var refDef = LevelOf(numId, levels, refLevel);
                var value = _counters.TryGetValue((absId, refLevel), out var c) ? c : StartOf(numId, refLevel, refDef);
                return Format(value, refDef?.Format ?? "decimal");
            });
            return new DocListInfo(DocListKind.Numbered, level, marker);
        }
        catch (Exception)
        {
            return Bullet(level);
        }
    }

    /// <summary>An abstract list that only says &lt;w:numStyleLink&gt; takes its levels from the style's list.</summary>
    private int FollowStyleLink(int absId)
    {
        for (var hop = 0; hop < 5; hop++)
        {
            if (_abstract.TryGetValue(absId, out var levels) && levels.Count > 0) return absId;
            if (_styleNumId is null || !_styleLinks.TryGetValue(absId, out var style)) return absId;
            var linkedNum = _styleNumId(style);
            if (linkedNum is null || !_numToAbstract.TryGetValue(linkedNum.Value, out var next) || next == absId) return absId;
            absId = next;
        }
        return absId;
    }

    private LevelDef? LevelOf(int numId, Dictionary<int, LevelDef> levels, int level) =>
        _levelOverrides.TryGetValue((numId, level), out var o) ? o : levels.TryGetValue(level, out var d) ? d : null;

    private int StartOf(int numId, int level, LevelDef? def) =>
        _startOverrides.TryGetValue((numId, level), out var s) ? s : def?.Start ?? 1;

    private static DocListInfo Bullet(int level) => new(DocListKind.Bullet, level, "•");

    internal static string Format(int n, string format)
    {
        if (n < 0) n = 0;
        return format switch
        {
            "lowerLetter" => Letters(n, false),
            "upperLetter" => Letters(n, true),
            "lowerRoman" => Roman(n).ToLowerInvariant(),
            "upperRoman" => Roman(n),
            "decimalZero" => n.ToString("00", CultureInfo.InvariantCulture),
            _ => n.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static string Letters(int n, bool upper)
    {
        if (n <= 0) return upper ? "A" : "a";
        var sb = new StringBuilder();
        var baseChar = upper ? 'A' : 'a';
        var rep = (n - 1) / 26 + 1;
        var ch = (char)(baseChar + (n - 1) % 26);
        for (var i = 0; i < rep; i++) sb.Append(ch);
        return sb.ToString();
    }

    private static string Roman(int n)
    {
        if (n <= 0 || n >= 4000) return n.ToString(CultureInfo.InvariantCulture);
        int[] values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
        string[] symbols = ["M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I"];
        var sb = new StringBuilder();
        for (var i = 0; i < values.Length; i++)
            while (n >= values[i]) { sb.Append(symbols[i]); n -= values[i]; }
        return sb.ToString();
    }
}
