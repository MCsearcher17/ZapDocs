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
    /// <summary>Collects a paragraph's content; a page break inside the paragraph starts a new segment.</summary>
    private sealed class ParaAcc
    {
        public sealed class Segment
        {
            public readonly List<DocRun> Runs = new();
            public readonly List<DocBlock> Extras = new();
        }

        public readonly List<Segment> Segments = [new Segment()];

        public Segment Current => Segments[^1];

        public void PageBreak() => Segments.Add(new Segment());
    }

    private sealed record NoteSource(DocNoteKind Kind, long Id, string Mark);

    private readonly MainDocumentPart _main;
    private readonly DocxStyles _styles;
    private readonly DocxNumbering _numbering;
    private readonly CancellationToken _ct;
    private readonly List<NoteSource> _noteRefs = new();
    private readonly Dictionary<(DocNoteKind, long), string> _noteMarks = new();
    private int _textBoxDepth;

    private DocxReader(MainDocumentPart main, CancellationToken ct)
    {
        _main = main;
        _ct = ct;
        _styles = new DocxStyles(main);
        Numbering? numbering = null;
        try { numbering = main.NumberingDefinitionsPart?.Numbering; }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn($"Ignoring an unreadable numbering part: {ex.Message}"); }
        _numbering = new DocxNumbering(numbering, _styles.NumIdOfStyle);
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
        return new DocModel(blocks, ReadPageSetup(body), ReadNotes());
    }

    // ---- footnotes / endnotes -----------------------------------------------------------------------------------

    private string NoteMark(DocNoteKind kind, long id)
    {
        if (_noteMarks.TryGetValue((kind, id), out var mark)) return mark;
        var n = _noteRefs.Count(r => r.Kind == kind) + 1;
        // Word's defaults: footnotes 1, 2, 3 ...; endnotes i, ii, iii ...
        mark = kind == DocNoteKind.Footnote
            ? n.ToString(CultureInfo.InvariantCulture)
            : DocxNumbering.Format(n, "lowerRoman");
        _noteMarks[(kind, id)] = mark;
        _noteRefs.Add(new NoteSource(kind, id, mark));
        return mark;
    }

    private IReadOnlyList<DocNote> ReadNotes()
    {
        if (_noteRefs.Count == 0) return Array.Empty<DocNote>();
        var notes = new List<DocNote>();
        try
        {
            var footnotes = _main.FootnotesPart?.Footnotes?.Elements<Footnote>()
                .Where(f => f.Id?.Value is { } id)
                .GroupBy(f => f.Id!.Value).ToDictionary(g => g.Key, g => (OpenXmlElement)g.First());
            var endnotes = _main.EndnotesPart?.Endnotes?.Elements<Endnote>()
                .Where(f => f.Id?.Value is { } id)
                .GroupBy(f => f.Id!.Value).ToDictionary(g => g.Key, g => (OpenXmlElement)g.First());

            // Footnotes first, then endnotes, each in the order they are first referenced. A note may itself
            // reference another note, so the list can grow while it is read.
            foreach (var kind in new[] { DocNoteKind.Footnote, DocNoteKind.Endnote })
            {
                for (var i = 0; i < _noteRefs.Count; i++)
                {
                    var r = _noteRefs[i];
                    if (r.Kind != kind) continue;
                    var source = kind == DocNoteKind.Footnote ? footnotes : endnotes;
                    var blocks = new List<DocBlock>();
                    if (source is not null && source.TryGetValue(r.Id, out var el))
                    {
                        WalkBlocks(el.ChildElements, blocks);
                    }
                    notes.Add(new DocNote(kind, r.Mark, TrimNoteStart(blocks)));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Skipping unreadable footnotes/endnotes: {ex.Message}");
        }
        return notes;
    }

    /// <summary>The note text usually starts with a space after the (skipped) automatic mark.</summary>
    private static IReadOnlyList<DocBlock> TrimNoteStart(List<DocBlock> blocks)
    {
        var i = blocks.FindIndex(b => b is DocParagraph);
        if (i < 0 || blocks[i] is not DocParagraph p || p.Runs.Count == 0) return blocks;
        var runs = p.Runs.ToList();
        while (runs.Count > 0)
        {
            var t = runs[0].Text.TrimStart(' ', '\u00A0', '\t');
            if (t.Length > 0) { runs[0] = runs[0] with { Text = t }; break; }
            runs.RemoveAt(0);
        }
        blocks[i] = p with { Runs = runs };
        return blocks;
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
                case InsertedRun or MoveToRun:
                    // Tracked insertions can wrap whole paragraphs; the insertion is part of the current text.
                    WalkBlocks(child.ChildElements, output);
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
        foreach (var row in Unwrap<TableRow>(t))
        {
            var cells = new List<DocCell>();
            foreach (var cell in Unwrap<TableCell>(row))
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

    /// <summary>
    /// Direct children of type <typeparamref name="T"/>, also those wrapped in content controls (w:sdt) or custom XML,
    /// which Word uses for repeating sections and data-bound rows and cells.
    /// </summary>
    private static IEnumerable<T> Unwrap<T>(OpenXmlElement parent) where T : OpenXmlElement
    {
        foreach (var child in parent.ChildElements)
        {
            switch (child)
            {
                case T match:
                    yield return match;
                    break;
                case SdtRow or SdtCell or SdtContentRow or SdtContentCell or CustomXmlRow or CustomXmlCell:
                    foreach (var inner in Unwrap<T>(child)) yield return inner;
                    break;
            }
        }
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

        // A paragraph without any text still produces one (empty) paragraph, except when it only holds pictures
        // or text boxes. A page break inside the paragraph splits it: "A<br type=page/>B" becomes A, page break, B.
        var anyText = acc.Segments.Any(seg => seg.Runs.Count > 0);
        var anyExtras = acc.Segments.Any(seg => seg.Extras.Count > 0);
        var listUsed = false;
        for (var i = 0; i < acc.Segments.Count; i++)
        {
            var seg = acc.Segments[i];
            if (i > 0) AddPageBreak(output);
            var emit = seg.Runs.Count > 0 || (!anyText && i == 0 && (!anyExtras || list is not null));
            if (emit)
            {
                output.Add(new DocParagraph(seg.Runs, heading, listUsed ? null : list, align, before, after));
                listUsed = true;
            }
            output.AddRange(seg.Extras);
        }

        var sect = pPr?.GetFirstChild<SectionProperties>();
        var sectType = sect?.GetFirstChild<SectionType>()?.Val?.InnerText;
        if (sect is not null && sectType != "continuous") AddPageBreak(output);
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
                case Hyperlink or SimpleField or InsertedRun or MoveToRun or SdtRun or SdtContentRun or CustomXmlRun
                    or BidirectionalOverride or BidirectionalEmbedding:
                    CollectInline(child, paraStyle, acc);
                    break;
                case DeletedRun or MoveFromRun:
                    // Tracked deletions are not part of the current text.
                    break;
                case AlternateContent ac:
                    if (PickBranch(ac) is { } branch) CollectInline(branch, paraStyle, acc);
                    break;
                case DocumentFormat.OpenXml.Math.OfficeMath or DocumentFormat.OpenXml.Math.Paragraph:
                    var math = string.Concat(child.Descendants<DocumentFormat.OpenXml.Math.Text>().Select(t => t.Text));
                    if (math.Length > 0) acc.Current.Runs.Add(new DocRun(math, false, false, false, null));
                    break;
                case OpenXmlUnknownElement unknown when unknown.LocalName == "smartTag":
                    // w:smartTag has no class in Open XML SDK 3.x, so its runs arrive as unknown XML. Re-parse them.
                    CollectSmartTag(unknown, paraStyle, acc);
                    break;
            }
        }
    }

    private void CollectSmartTag(OpenXmlUnknownElement smartTag, StyleProps paraStyle, ParaAcc acc)
    {
        foreach (var child in smartTag.ChildElements)
        {
            if (child.NamespaceUri != smartTag.NamespaceUri) continue;
            switch (child.LocalName)
            {
                case "r":
                    AddRun(new Run(child.OuterXml), paraStyle, acc);
                    break;
                case "smartTag" when child is OpenXmlUnknownElement nested:
                    CollectSmartTag(nested, paraStyle, acc);
                    break;
                case "hyperlink" or "fldSimple" or "ins" or "customXml" or "sdt":
                    var wrapper = new Paragraph();
                    wrapper.InnerXml = child.OuterXml;
                    CollectInline(wrapper, paraStyle, acc);
                    break;
            }
        }
    }

    /// <summary>The mc:Choice Word wrote (modern markup) or else the mc:Fallback, never both.</summary>
    private static OpenXmlElement? PickBranch(AlternateContent ac) =>
        (OpenXmlElement?)ac.GetFirstChild<AlternateContentChoice>() ?? ac.GetFirstChild<AlternateContentFallback>();

    private void AddRun(Run run, StyleProps paraStyle, ParaAcc acc)
    {
        var rPr = run.RunProperties;
        var cs = _styles.ResolveCharacter(rPr?.RunStyle?.Val?.Value);
        var direct = new StyleProps();
        DocxStyles.ReadRunProps(rPr, direct);

        bool bold = direct.Bold ?? cs.Bold ?? paraStyle.Bold ?? false;
        bool italic = direct.Italic ?? cs.Italic ?? paraStyle.Italic ?? false;
        bool underline = direct.Underline ?? cs.Underline ?? paraStyle.Underline ?? false;
        bool hidden = direct.Hidden ?? cs.Hidden ?? paraStyle.Hidden ?? false;
        double? size = direct.SizePt ?? cs.SizePt ?? paraStyle.SizePt;

        // Hidden text (w:vanish) is not shown or printed by Word, so it is not converted either.
        if (hidden) return;

        var sb = new StringBuilder();
        void Flush()
        {
            if (sb.Length == 0) return;
            acc.Current.Runs.Add(new DocRun(sb.ToString(), bold, italic, underline, size));
            sb.Clear();
        }

        foreach (var el in run.ChildElements)
        {
            switch (el)
            {
                case Text t:
                    sb.Append(t.Text);
                    break;
                case TabChar or PositionalTab:
                    sb.Append('\t');
                    break;
                case NoBreakHyphen:
                    sb.Append('-');
                    break;
                case SoftHyphen:
                    // Only visible when Word breaks the line there.
                    break;
                case CarriageReturn:
                    sb.Append('\n');
                    break;
                case Break br:
                    if (br.Type?.InnerText == "page")
                    {
                        Flush();
                        acc.PageBreak();
                    }
                    else sb.Append('\n');
                    break;
                case FootnoteReference fr when fr.Id?.Value is { } fid:
                    var fmark = NoteMark(DocNoteKind.Footnote, fid);
                    if (fr.CustomMarkFollows?.Value != true) sb.Append(DocModel.NoteMarker(fmark));
                    break;
                case EndnoteReference er when er.Id?.Value is { } eid:
                    var emark = NoteMark(DocNoteKind.Endnote, eid);
                    if (er.CustomMarkFollows?.Value != true) sb.Append(DocModel.NoteMarker(emark));
                    break;
            }
        }
        Flush();

        // Text boxes (DrawingML wps:txbx or VML v:textbox) become their own paragraphs after this one.
        foreach (var box in FindTextBoxes(run))
        {
            if (_textBoxDepth > 8) break;
            _textBoxDepth++;
            try { WalkBlocks(box.ChildElements, acc.Current.Extras); }
            finally { _textBoxDepth--; }
        }

        foreach (var drawing in run.Descendants<DocumentFormat.OpenXml.Wordprocessing.Drawing>())
        {
            // Pictures inside a text box of this run are read together with the text box.
            if (drawing.Ancestors<TextBoxContent>().Any(tb => tb.Ancestors<Run>().Contains(run))) continue;
            var img = ReadImage(drawing);
            if (img is not null) acc.Current.Extras.Add(img);
        }
    }

    /// <summary>Outermost text box contents in <paramref name="element"/>, one branch per mc:AlternateContent.</summary>
    private static IEnumerable<TextBoxContent> FindTextBoxes(OpenXmlElement element)
    {
        foreach (var child in element.ChildElements)
        {
            switch (child)
            {
                case TextBoxContent box:
                    yield return box;
                    break;
                case AlternateContent ac:
                    if (PickBranch(ac) is { } branch)
                        foreach (var b in FindTextBoxes(branch)) yield return b;
                    break;
                case Text or RunProperties:
                    break;
                default:
                    foreach (var b in FindTextBoxes(child)) yield return b;
                    break;
            }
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
