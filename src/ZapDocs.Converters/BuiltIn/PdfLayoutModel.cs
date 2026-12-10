namespace ZapDocs.Converters.BuiltIn;

/// <summary>One extracted word with the formatting and geometry the DOCX writer needs (PDF coordinates, y grows upwards).</summary>
internal sealed record PdfWord(
    string Text,
    bool Bold,
    bool Italic,
    double Size,
    double Left,
    double Right,
    double Top,
    double Bottom);

/// <summary>A group of lines (each a left-to-right list of words) that belong together, in reading order.</summary>
internal sealed record PdfBlock(IReadOnlyList<IReadOnlyList<PdfWord>> Lines);

/// <summary>A formatted piece of text inside a paragraph.</summary>
internal sealed record PdfRun(string Text, bool Bold, bool Italic, double Size);

internal enum PdfParagraphStyle
{
    Normal,
    Heading1,
    Heading2,
    Heading3,
}

internal enum PdfAlignment
{
    Left,
    Center,
}

/// <summary>A paragraph of the output document, in neutral form.</summary>
internal sealed class PdfParagraphModel
{
    public PdfParagraphModel(List<PdfRun> runs, double size, bool bold, double left, double right, bool isListItem)
    {
        Runs = runs;
        Size = size;
        Bold = bold;
        Left = left;
        Right = right;
        IsListItem = isListItem;
        CharCount = runs.Sum(r => r.Text.Length);
    }

    public List<PdfRun> Runs { get; }

    /// <summary>Dominant font size (points) weighted by character count.</summary>
    public double Size { get; }

    /// <summary>True when most characters are bold.</summary>
    public bool Bold { get; }

    public double Left { get; }
    public double Right { get; }
    public bool IsListItem { get; }
    public int CharCount { get; }

    public PdfParagraphStyle Style { get; set; } = PdfParagraphStyle.Normal;
    public PdfAlignment Alignment { get; set; } = PdfAlignment.Left;
}

/// <summary>An image to embed, already encoded as PNG or JPEG. Sizes are in PDF points.</summary>
internal sealed class PdfImageModel
{
    public PdfImageModel(byte[] data, bool isPng, double widthPt, double heightPt, double top)
    {
        Data = data;
        IsPng = isPng;
        WidthPt = widthPt;
        HeightPt = heightPt;
        Top = top;
    }

    public byte[] Data { get; }
    public bool IsPng { get; }
    public double WidthPt { get; }
    public double HeightPt { get; }
    public double Top { get; }
}

/// <summary>Everything extracted from one PDF page.</summary>
internal sealed class PdfPageModel
{
    public PdfPageModel(double width, double height)
    {
        Width = width;
        Height = height;
    }

    public double Width { get; }
    public double Height { get; }
    public List<PdfParagraphModel> Paragraphs { get; } = [];

    /// <summary>Images ordered top to bottom.</summary>
    public List<PdfImageModel> Images { get; } = [];
}
