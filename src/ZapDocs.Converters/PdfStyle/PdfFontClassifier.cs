using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ZapDocs.Converters.PdfStyle;

public static partial class PdfFontClassifier
{
    private const int FlagFixedPitch = 1;
    private const int FlagSerif = 2;
    private const int FlagItalic = 64;
    private const int FlagForceBold = 262144;
    private const int MaxCacheEntries = 4096;

    private const string TimesNewRoman = "Times New Roman";
    private const string Arial = "Arial";
    private const string CourierNew = "Courier New";
    private const string CambriaMath = "Cambria Math";

    private static readonly ConcurrentDictionary<(string?, double?, int?, double?, double?), PdfFontTraits> Cache = new();

    private static readonly Regex SubsetTag = new("^[A-Z]{6}\\+", RegexOptions.CultureInvariant);

    // Splits at separators and at camel-case / digit boundaries: "TimesNewRomanPS-BoldItalicMT" → Times New Roman PS Bold Italic MT.
    private static readonly Regex TokenSplit = new(
        "[\\s,\\-_+/.]+|(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|(?<=[A-Za-z])(?=[0-9])|(?<=[0-9])(?=[A-Za-z])",
        RegexOptions.CultureInvariant);

    private static readonly HashSet<string> BoldTokens = new(StringComparer.Ordinal)
    {
        "bold", "black", "heavy", "semibold", "demibold", "demi", "medi", "medium", "extrabold", "ultrabold",
        "bd", "bld", "bolditalic",
    };

    private static readonly HashSet<string> LightTokens = new(StringComparer.Ordinal)
    {
        "light", "thin", "book", "regular", "regu", "roman", "lt", "extralight", "ultralight", "hairline",
    };

    private static readonly HashSet<string> ItalicTokens = new(StringComparer.Ordinal)
    {
        "italic", "ital", "oblique", "obl", "slanted", "it", "kursiv", "cursive",
    };

    // Compact (lower-case letters and digits only) name prefix → Windows family. First match wins.
    private static readonly (string[] Prefixes, string Family)[] FamilyTable =
    [
        (new[] { "nimbusrom", "texgyretermes", "times", "liberationserif", "tinos", "freeserif", "stix", "xits", "termes" }, TimesNewRoman),
        (new[] { "arialnarrow" }, "Arial Narrow"),
        (new[] { "nimbussan", "texgyreheros", "helvetica", "arial", "liberationsans", "arimo", "freesans", "heros" }, Arial),
        (new[] { "nimbusmon", "texgyrecursor", "courier", "liberationmono", "cousine", "freemono" }, CourierNew),
        (new[] { "urwpalladio", "texgyrepagella", "p052", "palatinolinotype", "palatino", "pagella" }, "Palatino Linotype"),
        (new[] { "bookantiqua" }, "Book Antiqua"),
        (new[] { "urwbookman", "bookmanoldstyle", "bookman" }, "Bookman Old Style"),
        (new[] { "centuryschoolbook", "centuryschl", "newcenturyschlbk", "texgyreschola", "c059", "urwschoolbook" }, "Century Schoolbook"),
        (new[] { "centurygothic", "urwgothic", "avantgarde", "texgyreadventor" }, "Century Gothic"),
        // Carlito, Caladea and Gelasio are the metric-compatible open fonts LibreOffice and Google Docs embed.
        (new[] { "calibri", "carlito" }, "Calibri"),
        (new[] { "cambria", "caladea" }, "Cambria"),
        (new[] { "georgia", "gelasio" }, "Georgia"),
        (new[] { "garamond" }, "Garamond"),
        (new[] { "segoeui" }, "Segoe UI"),
        (new[] { "verdana" }, "Verdana"),
        (new[] { "tahoma" }, "Tahoma"),
        (new[] { "trebuchet" }, "Trebuchet MS"),
        (new[] { "comicsans" }, "Comic Sans MS"),
        (new[] { "consolas" }, "Consolas"),
        (new[] { "lucidaconsole" }, "Lucida Console"),
        (new[] { "lucidasansunicode" }, "Lucida Sans Unicode"),
        (new[] { "candara" }, "Candara"),
        (new[] { "constantia" }, "Constantia"),
        (new[] { "corbel" }, "Corbel"),
        (new[] { "impact" }, "Impact"),
    ];

    private static readonly string[] BodyFamilyPrefixes =
        ["cmr", "cmbx", "cmti", "cmsl", "cmcsc", "cmdunh", "cmunrm", "cmunbx", "cmunti", "cmunsl", "cmunbi", "lmroman"];

    private static readonly string[] MathPrefixes = ["cmsy", "cmex", "cmmi", "cmbsy", "cmmib", "msam", "msbm", "lmmath"];

    /// <summary>
    /// Maps a PDF font and its descriptor values to a Windows family, weight and slant (FIDELITY.md rules 1–3).
    /// <para>
    /// <b>Family</b> is a Windows font name (Times New Roman, Arial, Courier New, Cambria Math, Calibri …) or the
    /// empty string. An empty family means "use the document body family": it is returned for Computer/Latin
    /// Modern text fonts (CMR, CMBX, CMTI, CMSL, LMRoman …), whose letters and digits LaTeX mixes with the body
    /// font, and when nothing at all is known about the font. <see cref="PdfStyleExtractor"/> substitutes the
    /// body family (and keeps Cambria Math for real math symbols).
    /// </para>
    /// <para>
    /// Symbol and math fonts (CMSY, CMEX, CMMI, *Math*) map to Cambria Math; their descriptor values (StemV,
    /// ItalicAngle, Flags) are meaningless and ignored: bold comes from the name only and math-italic
    /// fonts (CMMI) are italic. Pure and thread-safe; results are cached.
    /// </para>
    /// </summary>
    /// <param name="fontName">BaseFont, possibly with a subset tag ("MATFYV+NimbusRomNo9L-Medi").</param>
    /// <param name="fontWeight">/FontWeight (100..900) or null.</param>
    /// <param name="flags">/Flags (bit value 1 FixedPitch, 2 Serif, 64 Italic, 262144 ForceBold) or null.</param>
    /// <param name="stemV">/StemV or null (≥ 120 means bold for text fonts).</param>
    /// <param name="italicAngle">/ItalicAngle or null (non-zero means italic for text fonts).</param>
    public static PdfFontTraits Classify(string? fontName, double? fontWeight, int? flags, double? stemV, double? italicAngle)
    {
        var key = (fontName, fontWeight, flags, stemV, italicAngle);
        if (Cache.TryGetValue(key, out var cached))
            return cached;

        var traits = Compute(fontName, fontWeight, flags, stemV, italicAngle);
        if (Cache.Count >= MaxCacheEntries)
            Cache.Clear();
        Cache[key] = traits;
        return traits;
    }

    private static PdfFontTraits Compute(string? fontName, double? fontWeight, int? flags, double? stemV, double? italicAngle)
    {
        var name = SubsetTag.Replace((fontName ?? string.Empty).Trim(), string.Empty);
        var tokens = Tokenize(name);
        var compact = Compact(name);

        var nameBold = compact.Contains("bold", StringComparison.Ordinal) || tokens.Any(BoldTokens.Contains);
        var light = tokens.Any(LightTokens.Contains);
        var nameItalic = compact.Contains("italic", StringComparison.Ordinal)
            || compact.Contains("oblique", StringComparison.Ordinal)
            || tokens.Any(ItalicTokens.Contains);

        // Math and symbol fonts: only the name is trustworthy.
        if (StartsWithAny(compact, MathPrefixes) || compact.Contains("math", StringComparison.Ordinal))
        {
            var bold = nameBold || compact.StartsWith("cmbsy", StringComparison.Ordinal)
                || compact.StartsWith("cmmib", StringComparison.Ordinal);
            var italic = nameItalic || compact.StartsWith("cmmi", StringComparison.Ordinal)
                || compact.Contains("mathitalic", StringComparison.Ordinal);
            return new PdfFontTraits(CambriaMath, bold, italic);
        }

        // Computer Modern / Latin Modern variants.
        if (compact.StartsWith("cmss", StringComparison.Ordinal) || compact.StartsWith("cmunss", StringComparison.Ordinal)
            || compact.StartsWith("lmsans", StringComparison.Ordinal))
            return Finish(Arial, nameBold || compact.StartsWith("cmssbx", StringComparison.Ordinal),
                nameItalic || compact.StartsWith("cmssi", StringComparison.Ordinal),
                light, fontWeight, flags, stemV, italicAngle, textFont: false);

        if (compact.StartsWith("cmtt", StringComparison.Ordinal) || compact.StartsWith("cmitt", StringComparison.Ordinal)
            || compact.StartsWith("cmuntt", StringComparison.Ordinal) || compact.StartsWith("lmmono", StringComparison.Ordinal))
            return Finish(CourierNew, nameBold, nameItalic || compact.StartsWith("cmitt", StringComparison.Ordinal),
                light, fontWeight, flags, stemV, italicAngle, textFont: false);

        if (StartsWithAny(compact, BodyFamilyPrefixes))
        {
            var bold = nameBold || compact.StartsWith("cmbx", StringComparison.Ordinal)
                || compact.StartsWith("cmunbx", StringComparison.Ordinal) || compact.StartsWith("cmunbi", StringComparison.Ordinal);
            var italic = nameItalic || compact.StartsWith("cmti", StringComparison.Ordinal)
                || compact.StartsWith("cmsl", StringComparison.Ordinal) || compact.StartsWith("cmbxti", StringComparison.Ordinal)
                || compact.StartsWith("cmunti", StringComparison.Ordinal) || compact.StartsWith("cmunsl", StringComparison.Ordinal)
                || compact.StartsWith("cmunbi", StringComparison.Ordinal);
            // StemV of the CM fonts is not a weight signal; the bold variants are recognised by their names.
            return new PdfFontTraits(string.Empty, bold, italic);
        }

        var family = LookupFamily(compact);
        if (family is null)
        {
            if (name.Length == 0 && flags is null)
                family = string.Empty;
            else
                family = GuessFamily(compact, flags);
        }

        return Finish(family, nameBold, nameItalic, light, fontWeight, flags, stemV, italicAngle, textFont: true);
    }

    private static PdfFontTraits Finish(string family, bool nameBold, bool nameItalic, bool light,
        double? fontWeight, int? flags, double? stemV, double? italicAngle, bool textFont)
    {
        var bold = nameBold
            || (fontWeight is >= 500 and <= 1000)
            || (flags is { } f1 && (f1 & FlagForceBold) != 0)
            || (textFont && !light && stemV is >= 120);

        var italic = nameItalic
            || (flags is { } f2 && (f2 & FlagItalic) != 0)
            || (textFont && italicAngle is { } angle && Math.Abs(angle) > 0.01);

        return new PdfFontTraits(family, bold, italic);
    }

    private static string? LookupFamily(string compact)
    {
        foreach (var (prefixes, family) in FamilyTable)
        {
            foreach (var prefix in prefixes)
            {
                if (compact.StartsWith(prefix, StringComparison.Ordinal))
                    return family;
            }
        }

        return null;
    }

    private static string GuessFamily(string compact, int? flags)
    {
        if (compact.Contains("mono", StringComparison.Ordinal) || compact.Contains("courier", StringComparison.Ordinal)
            || compact.Contains("typewriter", StringComparison.Ordinal) || compact.Contains("consol", StringComparison.Ordinal))
            return CourierNew;
        if (flags is { } f && (f & FlagFixedPitch) != 0)
            return CourierNew;
        if (compact.Contains("sans", StringComparison.Ordinal) || compact.Contains("gothic", StringComparison.Ordinal)
            || compact.Contains("grotesk", StringComparison.Ordinal))
            return Arial;
        if (compact.Contains("serif", StringComparison.Ordinal) || compact.Contains("roman", StringComparison.Ordinal))
            return TimesNewRoman;
        if (flags is { } g)
            return (g & FlagSerif) != 0 ? TimesNewRoman : Arial;
        return TimesNewRoman;
    }

    private static List<string> Tokenize(string name)
    {
        var result = new List<string>();
        foreach (var part in TokenSplit.Split(name))
        {
            if (part.Length > 0)
                result.Add(part.ToLower(CultureInfo.InvariantCulture));
        }

        return result;
    }

    private static string Compact(string name)
    {
        var chars = new List<char>(name.Length);
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c))
                chars.Add(char.ToLowerInvariant(c));
        }

        return new string(chars.ToArray());
    }

    private static bool StartsWithAny(string value, string[] prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (value.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
