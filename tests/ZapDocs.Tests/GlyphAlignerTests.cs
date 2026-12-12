using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Tests;

/// <summary>
/// The PDF and DOCX sequences in these tests use distinct characters, so every 8-char shingle is unique and the
/// expected alignment is unambiguous.
/// </summary>
public class GlyphAlignerTests
{
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz0123456789";

    private static List<string> Chars(string text) => text.Select(c => c.ToString()).ToList();

    [Fact]
    public void Identical_sequences_map_one_to_one()
    {
        var text = Alphabet;

        var result = GlyphAligner.Align(Chars(text), Chars(text));

        Assert.Equal(Enumerable.Range(0, text.Length).ToArray(), result);
    }

    [Fact]
    public void Inserted_char_in_docx_maps_to_minus_one_and_the_rest_keeps_its_pdf_index()
    {
        // The DOCX has an extra 'X' at index 10 (for example a character Word added).
        var pdf = Chars(Alphabet);
        var docx = Chars(Alphabet.Insert(10, "X"));

        var result = GlyphAligner.Align(pdf, docx);

        Assert.Equal(docx.Count, result.Length);
        var expected = Enumerable.Range(0, docx.Count)
            .Select(i => i < 10 ? i : i == 10 ? -1 : i - 1)
            .ToArray();
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Deleted_char_in_docx_leaves_the_pdf_char_unmatched_and_later_chars_shift()
    {
        // The DOCX lost the PDF character at index 10 ('k').
        var pdf = Chars(Alphabet);
        var docx = Chars(Alphabet.Remove(10, 1));

        var result = GlyphAligner.Align(pdf, docx);

        Assert.Equal(docx.Count, result.Length);
        var expected = Enumerable.Range(0, docx.Count)
            .Select(i => i < 10 ? i : i + 1)
            .ToArray();
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Block_moved_to_the_end_is_found_by_the_second_pass()
    {
        // PDF: lowercase, digits, uppercase. DOCX: digits and uppercase first, then the lowercase block moved to the end.
        const string pdfText = "abcdefghijklmnopqrstuvwxyz" + "0123456789" + "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        const string docxText = "0123456789" + "ABCDEFGHIJKLMNOPQRSTUVWXYZ" + "abcdefghijklmnopqrstuvwxyz";

        var result = GlyphAligner.Align(Chars(pdfText), Chars(docxText));

        Assert.Equal(docxText.Length, result.Length);
        // Digits and uppercase (docx 0..35) start at pdf 26; the moved lowercase block (docx 36..61) is at pdf 0..25.
        var expected = Enumerable.Range(0, docxText.Length)
            .Select(k => k < 36 ? k + 26 : k - 36)
            .ToArray();
        Assert.Equal(expected, result);
        Assert.DoesNotContain(-1, result);
    }

    [Fact]
    public void Matched_pdf_indexes_are_increasing_within_the_anchored_part()
    {
        var pdf = Chars(Alphabet);
        var docx = Chars(Alphabet.Insert(10, "X").Remove(30, 1));

        var result = GlyphAligner.Align(pdf, docx);

        var matched = result.Where(index => index >= 0).ToArray();
        Assert.NotEmpty(matched);
        for (var i = 1; i < matched.Length; i++)
        {
            Assert.True(matched[i - 1] < matched[i],
                $"Matched PDF indexes must increase along the DOCX text, but {matched[i - 1]} is followed by {matched[i]}: [{string.Join(", ", result)}].");
        }
    }

    [Fact]
    public void Empty_inputs_return_empty_or_unmatched_arrays()
    {
        Assert.Empty(GlyphAligner.Align(new List<string>(), new List<string>()));
        Assert.Empty(GlyphAligner.Align(Chars("abcdefgh"), new List<string>()));

        var unmatched = GlyphAligner.Align(new List<string>(), Chars("abc"));
        Assert.Equal(new[] { -1, -1, -1 }, unmatched);
    }
}
