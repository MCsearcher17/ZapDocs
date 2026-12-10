namespace ZapDocs.Converters.BuiltIn;

/// <summary>Block-level element of a parsed DOCX body.</summary>
internal abstract record DocBlock;

/// <summary>Horizontal alignment of a paragraph.</summary>
internal enum DocAlign { Left, Center, Right, Justify }

/// <summary>Kind of list marker.</summary>
internal enum DocListKind { Bullet, Numbered }

/// <summary>One formatted piece of text. Text may contain "\t" and "\n".</summary>
internal sealed record DocRun(string Text, bool Bold, bool Italic, bool Underline, double? FontSizePt);

/// <summary>List information of a paragraph; <see cref="Marker"/> is the already rendered marker ("•", "1.", "a)").</summary>
internal sealed record DocListInfo(DocListKind Kind, int Level, string Marker);

/// <summary>A paragraph. <see cref="HeadingLevel"/> is 0 for body text, 1..6 for headings.</summary>
internal sealed record DocParagraph(
    IReadOnlyList<DocRun> Runs,
    int HeadingLevel,
    DocListInfo? List,
    DocAlign Alignment,
    double? SpaceBeforePt,
    double? SpaceAfterPt) : DocBlock
{
    /// <summary>All run texts concatenated.</summary>
    public string PlainText => string.Concat(Runs.Select(r => r.Text));
}

/// <summary>A table cell; <see cref="GridSpan"/> is at least 1.</summary>
internal sealed record DocCell(IReadOnlyList<DocParagraph> Paragraphs, int GridSpan);

/// <summary>A table row.</summary>
internal sealed record DocRow(IReadOnlyList<DocCell> Cells);

/// <summary>A table; <see cref="ColumnWidthsPt"/> is empty when the document has no grid.</summary>
internal sealed record DocTable(IReadOnlyList<DocRow> Rows, IReadOnlyList<double> ColumnWidthsPt) : DocBlock;

/// <summary>Explicit page break.</summary>
internal sealed record DocPageBreak : DocBlock;

/// <summary>A JPEG or PNG picture with its display size in points (0 when unknown).</summary>
internal sealed record DocImage(byte[] Bytes, string ContentType, double WidthPt, double HeightPt) : DocBlock;

/// <summary>Page size and margins in points.</summary>
internal sealed record DocPageSetup(double WidthPt, double HeightPt, double MarginTop, double MarginBottom, double MarginLeft, double MarginRight)
{
    /// <summary>A4 with 72pt margins.</summary>
    public static DocPageSetup Default { get; } = new(595.3, 841.9, 72, 72, 72, 72);
}

/// <summary>The parsed document.</summary>
internal sealed record DocModel(IReadOnlyList<DocBlock> Blocks, DocPageSetup Page);
