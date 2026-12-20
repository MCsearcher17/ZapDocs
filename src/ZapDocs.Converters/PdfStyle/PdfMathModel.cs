namespace ZapDocs.Converters.PdfStyle;

/// <summary>A node of a math expression read back from the glyph positions of a PDF (LaTeX display math).</summary>
internal abstract class MathNode
{
}

/// <summary>A horizontal sequence of nodes.</summary>
internal sealed class MathSeq : MathNode
{
    public List<MathNode> Items { get; } = [];

    public bool IsEmpty => Items.Count == 0;
}

/// <summary>One glyph (letters of the same style are merged when the equation is written).</summary>
/// <param name="Text">The character(s).</param>
/// <param name="Italic">Drawn slanted in the PDF (math variables).</param>
/// <param name="Bold">Drawn bold in the PDF.</param>
internal sealed class MathGlyph(string text, bool italic, bool bold) : MathNode
{
    public string Text { get; } = text;

    public bool Italic { get; } = italic;

    public bool Bold { get; } = bold;
}

/// <summary>A visible gap (LaTeX \quad, \, or the space of a \text{...}).</summary>
internal sealed class MathSpace(string text) : MathNode
{
    public string Text { get; } = text;
}

/// <summary>A stacked fraction (numerator over a bar over denominator).</summary>
internal sealed class MathFraction(MathSeq numerator, MathSeq denominator) : MathNode
{
    public MathSeq Numerator { get; } = numerator;

    public MathSeq Denominator { get; } = denominator;

    /// <summary>Size of numerator and denominator relative to the text: below 1 for a \tfrac / text-style fraction.</summary>
    public double Scale { get; init; } = 1;
}

/// <summary>A base with a subscript and/or a superscript.</summary>
internal sealed class MathScript(MathSeq @base, MathSeq? sub, MathSeq? sup) : MathNode
{
    public MathSeq Base { get; } = @base;

    public MathSeq? Sub { get; } = sub;

    public MathSeq? Sup { get; } = sup;
}

/// <summary>A square root.</summary>
internal sealed class MathRadical(MathSeq body) : MathNode
{
    public MathSeq Body { get; } = body;
}

/// <summary>Brackets that grow with their content (around a fraction).</summary>
internal sealed class MathDelimiter(string open, string close, MathSeq body) : MathNode
{
    public string Open { get; } = open;

    public string Close { get; } = close;

    public MathSeq Body { get; } = body;
}

/// <summary>One line of a display equation, with its equation number when the PDF shows one ("(9-3)").</summary>
internal sealed class MathRow
{
    public MathSeq Content { get; init; } = new();

    public string? Number { get; init; }

    /// <summary>Indices (into <see cref="PdfStyleMap.Glyphs"/>) of every glyph of this row, number included.</summary>
    public List<int> Glyphs { get; init; } = [];
}

/// <summary>A display equation block of the PDF: one or more consecutive rows (align environments, stacked lines).</summary>
internal sealed class MathBlock
{
    public int Page { get; init; }

    public List<MathRow> Rows { get; } = [];

    /// <summary>All glyph indices of the block.</summary>
    public HashSet<int> Glyphs { get; } = [];

    /// <summary>Smallest glyph index (reading order position of the block).</summary>
    public int First => Glyphs.Count == 0 ? -1 : Glyphs.Min();

    /// <summary>Body font size in half-points to use for the equation text.</summary>
    public int HalfPoints { get; init; } = 20;

    /// <summary>
    /// A formula inside a line of text (so far only a square root, which Word's reflow cannot write as text):
    /// one row, written as inline Office Math in place of Word's characters.
    /// </summary>
    public bool Inline { get; init; }

    /// <summary>For an inline formula: the glyph right in front of it on its line (-1: none).</summary>
    public int Anchor { get; init; } = -1;
}
