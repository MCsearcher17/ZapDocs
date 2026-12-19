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

/// <summary>Kind of a note.</summary>
internal enum DocNoteKind { Footnote, Endnote }

/// <summary>A footnote or endnote; <see cref="Mark"/> is the marker also written at the reference ("1", "i").</summary>
internal sealed record DocNote(DocNoteKind Kind, string Mark, IReadOnlyList<DocBlock> Blocks);

/// <summary>The parsed document. <see cref="Notes"/> are in reference order, footnotes first, then endnotes.</summary>
internal sealed record DocModel(IReadOnlyList<DocBlock> Blocks, DocPageSetup Page, IReadOnlyList<DocNote> Notes)
{
    public DocModel(IReadOnlyList<DocBlock> blocks, DocPageSetup page) : this(blocks, page, Array.Empty<DocNote>()) { }

    /// <summary>Marker text written at a note reference and in front of the note text, e.g. "[1]".</summary>
    public static string NoteMarker(string mark) => "[" + mark + "]";

    /// <summary>
    /// The notes as plain blocks for writers that append them after the body: a separator line, then every note
    /// with its marker in front of its first paragraph. Empty when the document has no notes.
    /// </summary>
    public IReadOnlyList<DocBlock> NotesAsBlocks()
    {
        if (Notes.Count == 0) return Array.Empty<DocBlock>();
        var result = new List<DocBlock>
        {
            new DocParagraph(Array.Empty<DocRun>(), 0, null, DocAlign.Left, null, null),
            new DocParagraph([new DocRun("__________", false, false, false, null)], 0, null, DocAlign.Left, null, null),
        };
        foreach (var note in Notes)
        {
            var first = true;
            foreach (var block in note.Blocks)
            {
                if (first && block is DocParagraph p)
                {
                    var runs = new List<DocRun> { new(NoteMarker(note.Mark) + " ", false, false, false, null) };
                    runs.AddRange(p.Runs);
                    result.Add(p with { Runs = runs, List = null });
                    first = false;
                }
                else result.Add(block);
            }
            if (first)
                result.Add(new DocParagraph([new DocRun(NoteMarker(note.Mark), false, false, false, null)], 0, null, DocAlign.Left, null, null));
        }
        return result;
    }
}
