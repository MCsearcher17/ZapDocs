using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using ZapDocs.Converters.PdfStyle;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Writes the neutral page models to a .docx file with the Open XML SDK.</summary>
internal static class PdfDocxWriter
{
    private const double MarginPt = PdfParagraphBuilder.MarginPoints;
    private const int MarginTwips = 1080; // 0.75 inch
    private const double EmuPerPoint = 12700;

    public static void Write(
        string path,
        IReadOnlyList<PdfPageModel> pages,
        PdfTextStyle bodyStyle,
        double[] headingSizes,
        IProgress<double>? progress,
        double progressStart,
        CancellationToken ct)
    {
        var first = pages.Count > 0 ? pages[0] : new PdfPageModel(595, 842);
        var pageWidth = first.Width > 1 ? first.Width : 595;
        var pageHeight = first.Height > 1 ? first.Height : 842;
        var maxImageWidth = Math.Max(36, pageWidth - 2 * MarginPt);
        var maxImageHeight = Math.Max(36, pageHeight - 2 * MarginPt);

        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Document();
        var body = new Body();
        main.Document.Append(body);

        var stylesPart = main.AddNewPart<StyleDefinitionsPart>();
        stylesPart.Styles = PdfDocxStyles.Build(bodyStyle, headingSizes);

        uint nextDrawingId = 1;
        for (var pi = 0; pi < pages.Count; pi++)
        {
            ct.ThrowIfCancellationRequested();
            var page = pages[pi];
            Paragraph? last = null;

            foreach (var p in page.Paragraphs)
            {
                last = BuildParagraph(p);
                body.Append(last);
            }

            foreach (var image in page.Images)
            {
                last = BuildImageParagraph(main, image, maxImageWidth, maxImageHeight, nextDrawingId++);
                body.Append(last);
            }

            if (pi < pages.Count - 1)
            {
                var breakRun = new Run(new Break { Type = BreakValues.Page });
                if (last is null)
                {
                    last = new Paragraph();
                    body.Append(last);
                }

                last.Append(breakRun);
            }

            progress?.Report(progressStart + (1 - progressStart) * (pi + 1) / pages.Count);
        }

        body.Append(BuildSection(pageWidth, pageHeight));
        main.Document.Save();
    }

    private static SectionProperties BuildSection(double widthPt, double heightPt)
    {
        var w = ToTwips(widthPt);
        var h = ToTwips(heightPt);
        var size = new PageSize { Width = w, Height = h };
        if (w > h)
            size.Orient = PageOrientationValues.Landscape;

        return new SectionProperties(
            size,
            new PageMargin
            {
                Top = MarginTwips,
                Right = (uint)MarginTwips,
                Bottom = MarginTwips,
                Left = (uint)MarginTwips,
                Header = 720U,
                Footer = 720U,
                Gutter = 0U,
            });
    }

    private static uint ToTwips(double points) =>
        (uint)Math.Clamp(Math.Round(points * 20), 720, 31680); // Word limits pages to 0.5 .. 22 inch

    private static Paragraph BuildParagraph(PdfParagraphModel model)
    {
        var props = new ParagraphProperties();
        if (model.Style != PdfParagraphStyle.Normal)
        {
            props.Append(new ParagraphStyleId
            {
                Val = model.Style switch
                {
                    PdfParagraphStyle.Heading1 => "Heading1",
                    PdfParagraphStyle.Heading2 => "Heading2",
                    _ => "Heading3",
                },
            });
        }

        if (model.Alignment == PdfAlignment.Center)
            props.Append(new Justification { Val = JustificationValues.Center });

        var paragraph = new Paragraph();
        if (props.HasChildren)
            paragraph.Append(props);

        foreach (var run in model.Runs)
        {
            if (run.Text.Length == 0)
                continue;

            // Every run states family, size, bold and italic itself (explicit on/off, because a heading style
            // switches bold on); the element order follows the schema (rFonts, b, i, sz, vertAlign).
            var rp = new RunProperties(new RunFonts
            {
                Ascii = run.Family,
                HighAnsi = run.Family,
                ComplexScript = run.Family,
            });
            if (run.Bold)
            {
                rp.Append(new Bold());
                rp.Append(new BoldComplexScript());
            }
            else
            {
                rp.Append(new Bold { Val = false });
                rp.Append(new BoldComplexScript { Val = false });
            }

            if (run.Italic)
            {
                rp.Append(new Italic());
                rp.Append(new ItalicComplexScript());
            }
            else
            {
                rp.Append(new Italic { Val = false });
                rp.Append(new ItalicComplexScript { Val = false });
            }

            var halfPoints = run.HalfPoints.ToString(System.Globalization.CultureInfo.InvariantCulture);
            rp.Append(new FontSize { Val = halfPoints });
            rp.Append(new FontSizeComplexScript { Val = halfPoints });
            if (run.Script != 0)
            {
                rp.Append(new VerticalTextAlignment
                {
                    Val = run.Script > 0 ? VerticalPositionValues.Superscript : VerticalPositionValues.Subscript,
                });
            }

            paragraph.Append(new Run(rp, new Text(run.Text) { Space = SpaceProcessingModeValues.Preserve }));
        }

        return paragraph;
    }

    private static Paragraph BuildImageParagraph(
        MainDocumentPart main, PdfImageModel image, double maxWidthPt, double maxHeightPt, uint drawingId)
    {
        var scale = Math.Min(1.0, Math.Min(maxWidthPt / image.WidthPt, maxHeightPt / image.HeightPt));
        var cx = (long)Math.Max(1, Math.Round(image.WidthPt * scale * EmuPerPoint));
        var cy = (long)Math.Max(1, Math.Round(image.HeightPt * scale * EmuPerPoint));

        var imagePart = image.IsPng ? main.AddImagePart(ImagePartType.Png) : main.AddImagePart(ImagePartType.Jpeg);
        using (var ms = new MemoryStream(image.Data, writable: false))
            imagePart.FeedData(ms);
        var relId = main.GetIdOfPart(imagePart);
        var name = "image" + drawingId + (image.IsPng ? ".png" : ".jpg");

        var drawing = new Drawing(
            new DW.Inline(
                new DW.Extent { Cx = cx, Cy = cy },
                new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
                new DW.DocProperties { Id = drawingId, Name = "Picture " + drawingId },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = 0U, Name = name },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0L, Y = 0L },
                                    new A.Extents { Cx = cx, Cy = cy }),
                                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
                    { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
            {
                DistanceFromTop = 0U,
                DistanceFromBottom = 0U,
                DistanceFromLeft = 0U,
                DistanceFromRight = 0U,
            });

        return new Paragraph(new Run(drawing));
    }
}
