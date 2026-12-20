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
    private const double EmuPerPoint = 12700;

    public static void Write(
        string path,
        IReadOnlyList<PdfPageModel> pages,
        PdfTextStyle bodyStyle,
        double[] headingSizes,
        IProgress<double>? progress,
        double progressStart,
        CancellationToken ct) =>
        Write(path, pages, bodyStyle, headingSizes, new PdfPageSetup(), progress, progressStart, ct);

    public static void Write(
        string path,
        IReadOnlyList<PdfPageModel> pages,
        PdfTextStyle bodyStyle,
        double[] headingSizes,
        PdfPageSetup setup,
        IProgress<double>? progress,
        double progressStart,
        CancellationToken ct)
    {
        var first = pages.Count > 0 ? pages[0] : new PdfPageModel(595, 842);
        var pageWidth = first.Width > 1 ? first.Width : 595;
        var pageHeight = first.Height > 1 ? first.Height : 842;
        var maxImageWidth = Math.Max(36, pageWidth - setup.MarginLeft - setup.MarginRight);
        var maxImageHeight = Math.Max(36, pageHeight - setup.MarginTop - setup.MarginBottom);

        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Document();
        var body = new Body();
        main.Document.Append(body);

        var stylesPart = main.AddNewPart<StyleDefinitionsPart>();
        stylesPart.Styles = PdfDocxStyles.Build(bodyStyle, headingSizes);

        var textWidth = Math.Max(36, pageWidth - setup.MarginLeft - setup.MarginRight);
        var references = new List<OpenXmlElement>();
        AddRunningPart(main, setup.Header, true, HeaderFooterValues.Default, textWidth, references);
        AddRunningPart(main, setup.Footer, false, HeaderFooterValues.Default, textWidth, references);
        if (setup.DifferentFirstPage)
        {
            AddRunningPart(main, setup.FirstHeader, true, HeaderFooterValues.First, textWidth, references, always: true);
            AddRunningPart(main, setup.FirstFooter, false, HeaderFooterValues.First, textWidth, references, always: true);
        }

        uint nextDrawingId = 1;
        for (var pi = 0; pi < pages.Count; pi++)
        {
            ct.ThrowIfCancellationRequested();
            var page = pages[pi];
            OpenXmlElement? last = null;

            foreach (var block in page.Blocks)
            {
                switch (block)
                {
                    case PdfParagraphModel p:
                        last = BuildParagraph(p, marginLeft: setup.MarginLeft);
                        break;
                    case PdfTableModel t:
                        last = BuildTable(t, setup.MarginLeft);
                        break;
                    case PdfImageModel image:
                        last = BuildImageParagraph(main, image, maxImageWidth, maxImageHeight, nextDrawingId++);
                        break;
                    default:
                        continue;
                }

                body.Append(last);
            }

            if (pi < pages.Count - 1 && !page.Full)
            {
                var breakRun = new Run(new Break { Type = BreakValues.Page });
                if (last is Paragraph paragraph)
                {
                    paragraph.Append(breakRun);
                }
                else
                {
                    // After a table (or on an empty page) the break needs a paragraph of its own.
                    body.Append(new Paragraph(
                        new ParagraphProperties(new SpacingBetweenLines { Before = "0", After = "0", Line = "240", LineRule = LineSpacingRuleValues.Auto }),
                        breakRun));
                }
            }

            progress?.Report(progressStart + (1 - progressStart) * (pi + 1) / pages.Count);
        }

        body.Append(BuildSection(pageWidth, pageHeight, setup, references));
        main.Document.Save();
    }

    private static SectionProperties BuildSection(double widthPt, double heightPt, PdfPageSetup setup, List<OpenXmlElement> references)
    {
        var w = ToTwips(widthPt);
        var h = ToTwips(heightPt);
        var size = new PageSize { Width = w, Height = h };
        if (w > h)
            size.Orient = PageOrientationValues.Landscape;

        var section = new SectionProperties();
        foreach (var reference in references)
            section.Append(reference);
        section.Append(size);
        section.Append(new PageMargin
        {
            Top = Twips(setup.MarginTop),
            Right = (uint)Twips(setup.MarginRight),
            Bottom = Twips(setup.MarginBottom),
            Left = (uint)Twips(setup.MarginLeft),
            Header = (uint)Twips(setup.HeaderDistance),
            Footer = (uint)Twips(setup.FooterDistance),
            Gutter = 0U,
        });
        if (setup.FirstPageNumber is { } start)
            section.Append(new PageNumberType { Start = start });
        if (setup.DifferentFirstPage)
            section.Append(new TitlePage());
        return section;
    }

    private static uint ToTwips(double points) =>
        (uint)Math.Clamp(Math.Round(points * 20), 720, 31680); // Word limits pages to 0.5 .. 22 inch

    private static int SignedTwips(double points) => (int)Math.Round(Math.Clamp(points, -1584, 1584) * 20);

    private static int Twips(double points) => (int)Math.Round(Math.Clamp(points, 0, 1584) * 20);

    private static void AddRunningPart(
        MainDocumentPart main, List<PdfRunningLine> lines, bool header, HeaderFooterValues type, double textWidth,
        List<OpenXmlElement> references, bool always = false)
    {
        if (lines.Count == 0 && !always)
            return;

        var paragraphs = lines.Select(l => BuildRunningParagraph(l, header, textWidth)).ToList();
        if (paragraphs.Count == 0)
            paragraphs.Add(new Paragraph());

        if (header)
        {
            var part = main.AddNewPart<HeaderPart>();
            part.Header = new Header(paragraphs);
            part.Header.Save();
            references.Add(new HeaderReference { Type = type, Id = main.GetIdOfPart(part) });
        }
        else
        {
            var part = main.AddNewPart<FooterPart>();
            part.Footer = new Footer(paragraphs);
            part.Footer.Save();
            references.Add(new FooterReference { Type = type, Id = main.GetIdOfPart(part) });
        }
    }

    /// <summary>One header or footer line: its pieces separated by tabs to a centre and a right tab stop.</summary>
    private static Paragraph BuildRunningParagraph(PdfRunningLine line, bool header, double textWidth)
    {
        var props = new ParagraphProperties();
        var tabs = new Tabs();
        if (line.Pieces.Any(p => p.Position == PdfAlignment.Center) && line.Pieces.Count > 1)
            tabs.Append(new TabStop { Val = TabStopValues.Center, Position = Twips(textWidth / 2) });
        if (line.Pieces.Any(p => p.Position == PdfAlignment.Right) && line.Pieces.Count > 1)
            tabs.Append(new TabStop { Val = TabStopValues.Right, Position = Twips(textWidth) });

        if (line.Rule)
        {
            var border = new ParagraphBorders();
            if (header)
                border.Append(new BottomBorder { Val = BorderValues.Single, Size = 4, Space = 1, Color = "000000" });
            else
                border.Append(new TopBorder { Val = BorderValues.Single, Size = 4, Space = 1, Color = "000000" });
            props.Append(border);
        }

        if (tabs.HasChildren)
            props.Append(tabs);
        props.Append(new SpacingBetweenLines { Before = "0", After = "0", Line = "240", LineRule = LineSpacingRuleValues.Auto });
        if (line.Pieces.Count == 1)
        {
            var only = line.Pieces[0].Position;
            if (only != PdfAlignment.Left)
                props.Append(new Justification { Val = only == PdfAlignment.Center ? JustificationValues.Center : JustificationValues.Right });
        }

        var paragraph = new Paragraph(props);
        var hasCentre = tabs.ChildElements.OfType<TabStop>().Any(t => t.Val?.Value == TabStopValues.Center);
        var hasRight = tabs.ChildElements.OfType<TabStop>().Any(t => t.Val?.Value == TabStopValues.Right);
        var reached = PdfAlignment.Left;
        for (var i = 0; i < line.Pieces.Count; i++)
        {
            var (piece, position) = line.Pieces[i];
            if (line.Pieces.Count > 1)
            {
                // One tab for every stop between the current position and the piece's position.
                var tabsNeeded = 0;
                if (position > reached)
                {
                    if (hasCentre && reached < PdfAlignment.Center && position >= PdfAlignment.Center)
                        tabsNeeded++;
                    if (hasRight && position == PdfAlignment.Right)
                        tabsNeeded++;
                    reached = position;
                }

                if (tabsNeeded == 0 && i > 0)
                    paragraph.Append(new Run(new Text(" ") { Space = SpaceProcessingModeValues.Preserve }));
                for (var t = 0; t < tabsNeeded; t++)
                    paragraph.Append(new Run(new TabChar()));
            }

            AppendRuns(paragraph, piece);
        }

        return paragraph;
    }

    /// <summary>A table: fixed column widths from the PDF, grid borders or the booktabs rules, merged cells.</summary>
    private static Table BuildTable(PdfTableModel model, double marginLeft)
    {
        var widths = model.ColumnEdges.Zip(model.ColumnEdges.Skip(1), (a, b) => Math.Max(1, Twips(b - a))).ToList();
        var total = widths.Sum();
        var cellMargin = Math.Clamp(Twips(model.CellPadding), 0, 300);

        var props = new TableProperties(
            new TableWidth { Width = total.ToString(System.Globalization.CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa },
            new TableIndentation { Width = Twips(Math.Max(0, model.Left - marginLeft)), Type = TableWidthUnitValues.Dxa });
        if (model.Grid)
        {
            props.Append(new TableBorders(
                new TopBorder { Val = BorderValues.Single, Size = 4, Space = 0, Color = "000000" },
                new LeftBorder { Val = BorderValues.Single, Size = 4, Space = 0, Color = "000000" },
                new BottomBorder { Val = BorderValues.Single, Size = 4, Space = 0, Color = "000000" },
                new RightBorder { Val = BorderValues.Single, Size = 4, Space = 0, Color = "000000" },
                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Space = 0, Color = "000000" },
                new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Space = 0, Color = "000000" }));
        }

        props.Append(new TableLayout { Type = TableLayoutValues.Fixed });
        props.Append(new TableCellMarginDefault(
            new TopMargin { Width = "0", Type = TableWidthUnitValues.Dxa },
            new TableCellLeftMargin { Width = (short)cellMargin, Type = TableWidthValues.Dxa },
            new BottomMargin { Width = "0", Type = TableWidthUnitValues.Dxa },
            new TableCellRightMargin { Width = (short)cellMargin, Type = TableWidthValues.Dxa }));
        props.Append(new TableLook { Val = "0600" });

        var grid = new TableGrid(widths.Select(w => new GridColumn { Width = w.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
        var table = new Table(props, grid);

        for (var r = 0; r < model.Rows.Count; r++)
        {
            var row = new TableRow(new TableRowProperties(new CantSplit()));
            foreach (var cell in model.Rows[r])
            {
                var width = widths.Skip(cell.Column).Take(cell.ColumnSpan).Sum();
                var cellProps = new TableCellProperties(
                    new TableCellWidth { Width = width.ToString(System.Globalization.CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa });
                if (cell.ColumnSpan > 1)
                    cellProps.Append(new GridSpan { Val = cell.ColumnSpan });
                if (cell.VerticalMerge != PdfVerticalMerge.None)
                {
                    cellProps.Append(new VerticalMerge
                    {
                        Val = cell.VerticalMerge == PdfVerticalMerge.Restart ? MergedCellValues.Restart : MergedCellValues.Continue,
                    });
                }

                if (!model.Grid)
                {
                    var borders = new TableCellBorders();
                    if (model.RuleAboveRows.Contains(r))
                        borders.Append(new TopBorder { Val = BorderValues.Single, Size = 6, Space = 0, Color = "000000" });
                    if (r == model.Rows.Count - 1 && model.RuleBelowLastRow)
                        borders.Append(new BottomBorder { Val = BorderValues.Single, Size = 6, Space = 0, Color = "000000" });
                    if (borders.HasChildren)
                        cellProps.Append(borders);
                }

                if (cell.Shading is { } fill)
                    cellProps.Append(new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = fill });

                var tc = new TableCell(cellProps);
                if (cell.VerticalMerge != PdfVerticalMerge.Continue && cell.Paragraphs.Count > 0)
                {
                    foreach (var p in cell.Paragraphs)
                        tc.Append(BuildParagraph(p, inCell: true));
                }
                else
                {
                    tc.Append(new Paragraph(CellParagraphProperties(PdfAlignment.Left)));
                }

                row.Append(tc);
            }

            table.Append(row);
        }

        return table;
    }

    private static ParagraphProperties CellParagraphProperties(PdfAlignment alignment)
    {
        var props = new ParagraphProperties(
            new SpacingBetweenLines { Before = "0", After = "0", Line = "240", LineRule = LineSpacingRuleValues.Auto });
        if (alignment != PdfAlignment.Left)
            props.Append(new Justification { Val = alignment == PdfAlignment.Center ? JustificationValues.Center : JustificationValues.Right });
        return props;
    }

    private static Paragraph BuildParagraph(PdfParagraphModel model, bool inCell = false, double marginLeft = 0)
    {
        if (inCell)
        {
            var cellParagraph = new Paragraph(CellParagraphProperties(model.Alignment));
            AppendRuns(cellParagraph, model);
            return cellParagraph;
        }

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

        if (model.TabStops.Count > 0)
        {
            var tabs = new Tabs();
            foreach (var stop in model.TabStops.Select(x => Twips(x - marginLeft)).Distinct().OrderBy(x => x))
                tabs.Append(new TabStop { Val = TabStopValues.Left, Position = stop });
            props.Append(tabs);
        }

        if (model.SpaceBefore is not null || model.SpaceAfter is not null || model.LineSpacing is not null || model.ExactLineHeight is not null)
        {
            var spacing = new SpacingBetweenLines();
            if (model.SpaceBefore is { } before)
                spacing.Before = Twips(before).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (model.SpaceAfter is { } after)
                spacing.After = Twips(after).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (model.ExactLineHeight is { } exact)
            {
                spacing.Line = Twips(exact).ToString(System.Globalization.CultureInfo.InvariantCulture);
                spacing.LineRule = LineSpacingRuleValues.Exact;
            }
            else if (model.LineSpacing is { } line)
            {
                spacing.Line = ((int)Math.Round(line * 240)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                spacing.LineRule = LineSpacingRuleValues.Auto;
            }

            props.Append(spacing);
        }

        if (model.IndentLeft != 0 || model.IndentFirstLine != 0)
        {
            var indentation = new Indentation();
            if (model.IndentLeft != 0)
                indentation.Left = SignedTwips(model.IndentLeft).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (model.IndentFirstLine > 0)
                indentation.FirstLine = SignedTwips(model.IndentFirstLine).ToString(System.Globalization.CultureInfo.InvariantCulture);
            else if (model.IndentFirstLine < 0)
                indentation.Hanging = SignedTwips(-model.IndentFirstLine).ToString(System.Globalization.CultureInfo.InvariantCulture);
            props.Append(indentation);
        }

        if (model.Alignment != PdfAlignment.Left)
            props.Append(new Justification { Val = model.Alignment == PdfAlignment.Center ? JustificationValues.Center : JustificationValues.Right });

        var paragraph = new Paragraph();
        if (props.HasChildren)
            paragraph.Append(props);
        AppendRuns(paragraph, model);
        return paragraph;
    }

    /// <summary>Appends the runs of <paramref name="model"/>; a page number becomes a PAGE field.</summary>
    private static void AppendRuns(Paragraph paragraph, PdfParagraphModel model)
    {
        var pageNumberPending = model.PageNumberText;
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

            var text = run.Text;
            if (text.Contains('\t'))
            {
                var parts = text.Split('\t');
                for (var k = 0; k < parts.Length; k++)
                {
                    if (k > 0)
                        paragraph.Append(new Run((RunProperties)rp.CloneNode(true), new TabChar()));
                    if (parts[k].Length > 0)
                        paragraph.Append(new Run((RunProperties)rp.CloneNode(true), new Text(parts[k]) { Space = SpaceProcessingModeValues.Preserve }));
                }

                continue;
            }

            var at = pageNumberPending is null ? -1 : text.IndexOf(pageNumberPending, StringComparison.Ordinal);
            if (at < 0)
            {
                paragraph.Append(new Run(rp, new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
                continue;
            }

            if (at > 0)
                paragraph.Append(new Run((RunProperties)rp.CloneNode(true), new Text(text[..at]) { Space = SpaceProcessingModeValues.Preserve }));
            paragraph.Append(new Run((RunProperties)rp.CloneNode(true), new FieldChar { FieldCharType = FieldCharValues.Begin }));
            paragraph.Append(new Run((RunProperties)rp.CloneNode(true), new FieldCode(" PAGE ") { Space = SpaceProcessingModeValues.Preserve }));
            paragraph.Append(new Run((RunProperties)rp.CloneNode(true), new FieldChar { FieldCharType = FieldCharValues.Separate }));
            paragraph.Append(new Run((RunProperties)rp.CloneNode(true), new Text(pageNumberPending!)));
            paragraph.Append(new Run((RunProperties)rp.CloneNode(true), new FieldChar { FieldCharType = FieldCharValues.End }));
            var after = text[(at + pageNumberPending!.Length)..];
            if (after.Length > 0)
                paragraph.Append(new Run(rp, new Text(after) { Space = SpaceProcessingModeValues.Preserve }));
            pageNumberPending = null;
        }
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

        var imageParagraph = new Paragraph();
        if (image.Alignment == PdfAlignment.Center)
            imageParagraph.Append(new ParagraphProperties(new Justification { Val = JustificationValues.Center }));
        imageParagraph.Append(new Run(drawing));
        return imageParagraph;
    }
}
