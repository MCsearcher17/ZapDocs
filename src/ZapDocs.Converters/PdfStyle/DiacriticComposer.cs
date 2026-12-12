using System.Text;

namespace ZapDocs.Converters.PdfStyle;

public static partial class DiacriticComposer
{
    /// <summary>Spacing accent → combining mark (U+0300 block / U+0327 / U+0328).</summary>
    private static readonly Dictionary<char, char> CombiningMarks = new()
    {
        ['¸'] = '̧', // ¸ cedilla
        ['˘'] = '̆', // ˘ breve
        ['˙'] = '̇', // ˙ dot above
        ['¨'] = '̈', // ¨ diaeresis
        ['´'] = '́', // ´ acute
        ['`'] = '̀', // ` grave
        ['ˆ'] = '̂', // ˆ circumflex
        ['˜'] = '̃', // ˜ tilde
        ['ˇ'] = '̌', // ˇ caron
        ['¯'] = '̄', // ¯ macron
        ['˛'] = '̨', // ˛ ogonek
        ['˚'] = '̊', // ˚ ring above
    };

    /// <summary>
    /// Fixes text in which a base letter and its spacing accent are separate characters:
    /// "ALTINTAS¸" → "ALTINTAŞ", "¸S" → "Ş", "g˘" → "ğ", "o¨" → "ö", "I˙" → "İ", "e´" → "é".
    /// An accent is merged with the letter before it (preferred) or after it, and only when Unicode
    /// normalization (NFC) turns the pair into one precomposed letter. Accents without such a neighbour
    /// (for example a "¨" between spaces) and all other text are left unchanged. Pure and thread-safe.
    /// </summary>
    /// <param name="text">Any text; null or empty is returned as it is.</param>
    /// <returns>The text with composable base + accent pairs merged.</returns>
    public static string ComposeText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        var hasAccent = false;
        foreach (var c in text)
        {
            if (CombiningMarks.ContainsKey(c))
            {
                hasAccent = true;
                break;
            }
        }

        if (!hasAccent)
            return text;

        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (!CombiningMarks.ContainsKey(c))
            {
                sb.Append(c);
                continue;
            }

            if (sb.Length > 0 && TryCompose(sb[sb.Length - 1], c, out var before))
            {
                sb[sb.Length - 1] = before;
            }
            else if (i + 1 < text.Length && TryCompose(text[i + 1], c, out var after))
            {
                sb.Append(after);
                i++;
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>True for the twelve spacing accents that <see cref="ComposeText"/> understands.</summary>
    internal static bool IsSpacingAccent(char c) => CombiningMarks.ContainsKey(c);

    /// <summary>
    /// Composes a base letter and a spacing accent into one precomposed character.
    /// Fails when <paramref name="baseChar"/> is not a letter or NFC does not yield a single new character.
    /// </summary>
    internal static bool TryCompose(char baseChar, char accent, out char composed)
    {
        composed = baseChar;
        if (!char.IsLetter(baseChar) || !CombiningMarks.TryGetValue(accent, out var mark))
            return false;

        var normalized = string.Concat(baseChar.ToString(), mark.ToString()).Normalize(NormalizationForm.FormC);
        if (normalized.Length != 1 || normalized[0] == baseChar)
            return false;

        composed = normalized[0];
        return true;
    }

    /// <summary>String overload of <see cref="TryCompose(char, char, out char)"/>; the base must be a single UTF-16 letter.</summary>
    internal static bool TryCompose(string baseText, char accent, out string composed)
    {
        composed = baseText;
        if (baseText.Length != 1 || !TryCompose(baseText[0], accent, out var c))
            return false;

        composed = c.ToString();
        return true;
    }
}
