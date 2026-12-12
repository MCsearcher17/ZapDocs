using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Tests;

/// <summary>
/// Split diacritics (base letter + spacing accent) become precomposed letters (docs/FIDELITY.md rule 5).
/// Turkish letters are written as escapes so the expected values do not depend on the file encoding.
/// </summary>
public class DiacriticComposerTests
{
    [Theory]
    // S + spacing cedilla U+00B8 -> Ş (U+015E); the name "ALTINTAŞ" comes out of LaTeX's \c{S}.
    [InlineData("ALTINTAS¸", "ALTINTAŞ")]
    // Spacing cedilla written before the base letter.
    [InlineData("¸S", "Ş")]
    // Breve U+02D8 after g -> ğ (U+011F).
    [InlineData("g˘", "ğ")]
    // Dot above U+02D9 after I -> İ (U+0130).
    [InlineData("I˙", "İ")]
    // Diaeresis U+00A8 after o -> ö (U+00F6), and before o.
    [InlineData("o¨", "ö")]
    [InlineData("¨o", "ö")]
    // Cedilla after c -> ç (U+00E7).
    [InlineData("c¸", "ç")]
    // Inside a sentence: the precomposed result replaces only the split pair.
    [InlineData("Mert ALTINTAS¸", "Mert ALTINTAŞ")]
    public void ComposeText_merges_a_split_base_letter_and_spacing_accent(string input, string expected)
    {
        var actual = DiacriticComposer.ComposeText(input);

        Assert.True(string.Equals(actual, expected, StringComparison.Ordinal),
            $"ComposeText('{input}') should be '{expected}' but was '{actual}'.");
    }

    [Theory]
    [InlineData("Adjustable Linear DC Power Supply")]
    [InlineData("230 V rms / 50 Hz mains.")]
    [InlineData("")]
    // A lone diaeresis between spaces has no base letter, so it stays.
    [InlineData("a ¨ b")]
    // Spacing cedilla after x has no precomposed letter, so the text stays as written.
    [InlineData("x¸")]
    // Turkish text with precomposed letters is already NFC and must not change: Çağrı İstanbul öğrenci şöyle üçgen.
    [InlineData("Çağrı İstanbul öğrenci şöyle üçgen")]
    public void ComposeText_leaves_text_without_split_diacritics_unchanged(string input)
    {
        var actual = DiacriticComposer.ComposeText(input);

        Assert.True(string.Equals(actual, input, StringComparison.Ordinal),
            $"ComposeText('{input}') should stay unchanged but was '{actual}'.");
    }
}
