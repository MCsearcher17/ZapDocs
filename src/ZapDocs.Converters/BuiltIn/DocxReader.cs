using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ZapDocs.Core;
using Wp = DocumentFormat.OpenXml.Drawing.Wordprocessing;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Reads a .docx into a small immutable <see cref="DocModel"/> (pure Open XML SDK, no Word).</summary>
internal sealed class DocxReader
{
    private sealed class ParaAcc
    {
        public readonly List<DocRun> Runs = new();
        public readonly List<DocImage> Images = new();
        public bool PageBreak;
    }

    private readonly MainDocumentPart _main;
    private readonly DocxStyles _styles;
    private readonly DocxNumbering _numbering;
    private readonly CancellationToken _ct;

    private DocxReader(MainDocumentPart main, CancellationToken ct)
    {
        _main = main;
        _ct = ct;
        _styles = new DocxStyles(main);
        _numbering = new DocxNumbering(main.NumberingDefinitionsPart?.Numbering);
    }

    /// <summary>Parses the file. Throws <see cref="ConversionException"/> for damaged, protected or locked files.</summary>
    public static DocModel Read(string path, CancellationToken ct = default)
    {
        const string damaged = "The file is damaged or password protected.";
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = WordprocessingDocument.Open(fs, false);
            var main = doc.MainDocumentPart;
            var body = main?.Document?.Body;
            if (main is null || body is null)
                throw new ConversionException(ConversionErrorCode.CorruptFile, damaged);
            return new DocxReader(main, ct).Build(body);
        }
        catch (ConversionException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (FileNotFoundException ex)
        {
            throw new ConversionException(ConversionErrorCode.InputNotFound, ex.Message, ex);
        }
        catch (DirectoryNotFoundException ex)
        {
            throw new ConversionException(ConversionErrorCode.InputNotFound, ex.Message, ex);
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            throw new ConversionException(ConversionErrorCode.FileLocked, "The file is open in another program.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ConversionException(ConversionErrorCode.FileLocked, "The file cannot be read (access denied or in use).", ex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Everything else the Open XML SDK / System.IO.Packaging / XML parsing can throw on a damaged or
            // non-OOXML file (OpenXmlPackageException, InvalidDataException, XmlException, KeyNotFoundException ...).
            throw new ConversionException(ConversionErrorCode.CorruptFile, damaged, ex);
        }
    }

    private static bool IsSharingViolation(IOException ex)
    {
        var code = ex.HResult & 0xFFFF;
        return code is 32 or 33;
    }

    private DocModel Build(Body body)
    {
        var blocks = new List<DocBlock>();
        WalkBlocks(body.ChildElements, blocks);
        return new DocModel(blocks, ReadPageSetup(body));
    }

    private static DocPageSetup ReadPageSetup(Body body)
    {
        var def = DocPageSetup.Default;
        var sect = body.Elements<SectionProperties>().LastOrDefault();
        if (sect is null) return def;
        var size = sect.GetFirstChild<PageSize>();
        var mar = sect.GetFirstChild<PageMargin>();

        double? w = size?.Width?.Value;
        double? h = size?.Height?.Value;
        double width = w is > 0 ? w.Value / 20.0 : def.WidthPt;
        double height = h is > 0 ? h.Value / 20.0 : def.HeightPt;
        if (width < 72 || width > 14400) width = def.WidthPt;
        if (height < 72 || height > 14400) height = def.HeightPt;

        double? t = mar?.Top?.Value;
        double? b = mar?.Bottom?.Value;
        double? l = mar?.Left?.Value;
        double? r = mar?.Right?.Value;
        double top = t is >= 0 ? t.Value / 20.0 : def.MarginTop;
        double bottom = b is >= 0 ? b.Value / 20.0 : def.MarginBottom;
        double left = l is >= 0 ? l.Value / 20.0 : def.MarginLeft;
        double right = r is >= 0 ? r.Value / 20.0 : def.MarginRight;

        if (left + right > width - 72 || top + bottom > height - 72)
            return new DocPageSetup(width, height, def.MarginTop, def.MarginBottom, def.MarginLeft, def.MarginRight);
        return new DocPageSetup(width, height, top, bottom, left, right);
    }

    // ---- blocks -------------------------------------------------------------------------------------------------

    private void WalkBlocks(IEnumerable<OpenXmlElement> children, List<DocBlock> output)
    {
        foreach (var child in children)
        {
            _ct.ThrowIfCancellationRequested();
            switch (child)
            {
                case Paragraph p:
                    AddParagraph(p, output);
                    break;
                case Table t:
                    output.Add(BuildTable(t));
                    break;
                case SdtBlock sdt:
                    foreach (var content in sdt.Elements<SdtContentBlock>())
                        WalkBlocks(content.ChildElements, output);
                    break;
                case CustomXmlBlock cx:
                    WalkBlocks(cx.ChildElements, output);
                    break;
            }
        }
    }

    private static void AddPageBreak(List<DocBlock> output)
    {
        if (output.Count > 0 && output[^1] is DocPageBreak) return;
        output.Add(new DocPageBreak());
    }

    private DocTable BuildTable(Table t)
    {
        var widths = new List<double>();
        var grid = t.Elements<TableGrid>().FirstOrDefault();
        if (grid is not null)
        {
            foreach (var gc in grid.Elements<GridColumn>())
                widths.Add(DocxStyles.TwipsToPt(gc.Width?.InnerText) ?? 0);
            if (widths.Any(x => x <= 0)) widths.Clear();
        }

        var rows = new List<DocRow>();
        foreach (var row in t.Elements<TableRow>())
        {
            var cells = new List<DocCell>();
            foreach (var cell in row.Elements<TableCell>())
            {
                int? span = cell.TableCellProperties?.GridSpan?.Val?.Value;
                var inner = new List<DocBlock>();
                WalkBlocks(cell.ChildElements, inner);
                var paragraphs = new List<DocParagraph>();
                Flatten(inner, paragraphs);
                cells.Add(new DocCell(paragraphs, Math.Max(1, span ?? 1)));
            }
            rows.Add(new DocRow(cells));
        }
        return new DocTable(rows, widths);
    }

    private static void Flatten(List<DocBlock> blocks, List<DocParagraph> into)
    {
        foreach (var b in blocks)
        {
            if (b is DocParagraph p) into.Add(p);
            else if (b is DocTable nested)
                foreach (var row in nested.Rows)
                    foreach (var cell in row.Cells)
                        into.AddRange(cell.Paragraphs);
        }
    }

    // ---- paragraphs ---------------------------------------------------------------------------------------------

    private void AddParagraph(Paragraph p, List<DocBlock> output)
    {
        var pPr = p.ParagraphProperties;
        var st = _styles.ResolveParagraph(pPr?.ParagraphStyleId?.Val?.Value);

        int heading = st.Heading ?? 0;
        int? outline = pPr?.GetFirstChild<OutlineLevel>()?.Val?.Value;
        if (outline is >= 0 and <= 5) heading = outline.Value + 1;
        if (heading is < 0 or > 6) heading = 0;

        DocListInfo? list = null;
        var directNum = pPr?.NumberingProperties;
        int? numId = st.NumId;
        int? ilvl = st.Ilvl;
        if (directNum is not null)
        {
            numId = directNum.NumberingId?.Val?.Value ?? numId;
            ilvl = directNum.NumberingLevelReference?.Val?.Value ?? ilvl;
        }
        if (numId is > 0) list = _numbering.Next(numId.Value, ilvl ?? 0);

        var align = (pPr?.Justification?.Val?.InnerText ?? st.Align) switch
        {
            "center" => DocAlign.Center,
            "right" or "end" => DocAlign.Right,
            "both" or "distribute" => DocAlign.Justify,
            _ => DocAlign.Left,
        };

        var sp = pPr?.SpacingBetweenLines;
        double? before = DocxStyles.TwipsToPt(sp?.Before?.InnerText) ?? st.Before;
        double? after = DocxStyles.TwipsToPt(sp?.After?.InnerText) ?? st.After;

        var acc = new ParaAcc();
        CollectInline(p, st, acc);

        if (DocxStyles.OnOff(pPr?.PageBreakBefore) == true) AddPageBreak(output);

        var skip = acc.Runs.Count == 0 && acc.Images.Count > 0 && list is null;
        if (!skip)
            output.Add(new DocParagraph(acc.Runs, heading, list, align, before, after));
        output.AddRange(acc.Images);

        var sect = pPr?.GetFirstChild<SectionProperties>();
        var sectType = sect?.GetFirstChild<SectionType>()?.Val?.InnerText;
        if (acc.PageBreak || (sect is not null && sectType != "continuous")) AddPageBreak(output);
    }

    private void CollectInline(OpenXmlElement container, StyleProps paraStyle, ParaAcc acc)
    {
        foreach (var child in container.ChildElements)
        {
            switch (child)
            {
                case Run run:
                    AddRun(run, paraStyle, acc);
                    break;
                case Hyperlink or SimpleField or InsertedRun or SdtRun or SdtContentRun or CustomXmlRun:
                    CollectInline(child, paraStyle, acc);
                    break;
            }
        }
    }

    private void AddRun(Run run, StyleProps paraStyle, ParaAcc acc)
    {
        var rPr = run.RunProperties;
        var cs = _styles.ResolveCharacter(rPr?.RunStyle?.Val?.Value);
        var direct = new StyleProps();
        DocxStyles.ReadRunProps(rPr, direct);

        bool bold = direct.Bold ?? cs.Bold ?? paraStyle.Bold ?? false;
        bool italic = direct.Italic ?? cs.Italic ?? paraStyle.Italic ?? false;
        bool underline = direct.Underline ?? cs.Underline ?? paraStyle.Underline ?? false;
        double? size = direct.SizePt ?? cs.SizePt ?? paraStyle.SizePt;

        var sb = new StringBuilder();
        foreach (var el in run.ChildElements)
        {
            switch (el)
            {
                case Text t:
                    sb.Append(t.Text);
                    break;
                case TabChar:
                    sb.Append('\t');
                    break;
                case NoBreakHyphen:
                    sb.Append('-');
                    break;
                case CarriageReturn:
                    sb.Append('\n');
                    break;
                case Break br:
                    var type = br.Type?.InnerText;
                    if (type == "page") acc.PageBreak = true;
                    else sb.Append('\n');
                    break;
            }
        }
        if (sb.Length > 0) acc.Runs.Add(new DocRun(sb.ToString(), bold, italic, underline, size));

        foreach (var drawing in run.Descendants<DocumentFormat.OpenXml.Wordprocessing.Drawing>())
        {
            var img = ReadImage(drawing);
            if (img is not null) acc.Images.Add(img);
        }
    }

    private DocImage? ReadImage(DocumentFormat.OpenXml.Wordprocessing.Drawing drawing)
    {
        try
        {
            var blip = drawing.Descendants<DocumentFormat.OpenXml.Drawing.Blip>().FirstOrDefault();
            var rid = blip?.Embed?.Value;
            if (string.IsNullOrEmpty(rid)) return null;
            if (_main.GetPartById(rid) is not ImagePart part) return null;

            var ct = part.ContentType.ToLowerInvariant();
            if (ct == "image/jpg") ct = "image/jpeg";
            if (ct != "image/jpeg" && ct != "image/png") return null;

            using var ms = new MemoryStream();
            using (var s = part.GetStream()) s.CopyTo(ms);

            var extent = drawing.Descendants<Wp.Extent>().FirstOrDefault();
            long cx = extent?.Cx?.Value ?? 0;
            long cy = extent?.Cy?.Value ?? 0;
            return new DocImage(ms.ToArray(), ct, cx / 12700.0, cy / 12700.0);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Skipping an unreadable picture: {ex.Message}");
            return null;
        }
    }
}
