namespace ZapDocs.Converters.BuiltIn.DocxPdf;

/// <summary>Flows a <see cref="DocModel"/> onto pages and writes the PDF.</summary>
internal sealed class DocxPdfRenderer
{
    private const double CellPadding = 4;
    private const double CellParagraphGap = 2;

    private readonly DocModel _model;
    private readonly ParagraphLayouter _layouter;
    private readonly PdfDocumentWriter _pdf = new();
    private readonly Dictionary<byte[], PdfImageResource?> _imageCache = new(ReferenceEqualityComparer.Instance);
    private readonly double _pw, _ph, _ml, _mt, _mb, _cw;

    private PdfPageBuilder? _page;
    private double _y;

    public DocxPdfRenderer(DocModel model, FontFamilySet fonts)
    {
        _model = model;
        _layouter = new ParagraphLayouter(fonts);
        var pg = model.Page;
        if (pg.MarginLeft + pg.MarginRight > pg.WidthPt - 72 || pg.MarginTop + pg.MarginBottom > pg.HeightPt - 72)
            pg = DocPageSetup.Default;
        _pw = pg.WidthPt;
        _ph = pg.HeightPt;
        _ml = pg.MarginLeft;
        _mt = pg.MarginTop;
        _mb = pg.MarginBottom;
        _cw = pg.WidthPt - pg.MarginLeft - pg.MarginRight;
    }

    public void Render(string outputPath, IProgress<double>? progress, CancellationToken ct)
    {
        var blocks = _model.Blocks.Concat(_model.NotesAsBlocks()).ToList();
        var total = Math.Max(1, blocks.Count);
        for (var i = 0; i < blocks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            switch (blocks[i])
            {
                case DocParagraph p: RenderParagraph(p); break;
                case DocTable t: RenderTable(t); break;
                case DocImage img: RenderImage(img); break;
                case DocPageBreak: _page = null; break;
            }
            progress?.Report(0.95 * (i + 1) / total);
        }
        if (_pdf.PageCount == 0) EnsurePage();
        ct.ThrowIfCancellationRequested();
        _pdf.Save(outputPath);
    }

    // ---- page helpers -------------------------------------------------------------------------------------------

    private void EnsurePage()
    {
        if (_page is not null) return;
        _page = _pdf.AddPage(_pw, _ph);
        _y = _ph - _mt;
    }

    private bool AtTop => _page is not null && _y >= _ph - _mt - 0.01;

    /// <summary>Makes sure <paramref name="height"/> fits below the cursor, starting a new page if needed.</summary>
    private PdfPageBuilder Reserve(double height)
    {
        EnsurePage();
        if (_y - height < _mb - 0.01 && !AtTop)
        {
            _page = null;
            EnsurePage();
        }
        return _page!;
    }

    // ---- paragraphs ---------------------------------------------------------------------------------------------

    private void RenderParagraph(DocParagraph p)
    {
        var lp = _layouter.Layout(p, _cw);
        EnsurePage();
        var firstHeight = lp.Lines.Count > 0 ? lp.Lines[0].Height : 0;
        if (!AtTop)
        {
            if (_y - lp.Before - firstHeight < _mb - 0.01)
            {
                _page = null;
                EnsurePage();
            }
            else
            {
                _y -= lp.Before;
            }
        }

        foreach (var line in lp.Lines)
        {
            var page = Reserve(line.Height);
            LinePainter.Draw(_pdf, page, line, _ml, _y);
            _y -= line.Height;
        }
        _y -= lp.After;
    }

    // ---- images -------------------------------------------------------------------------------------------------

    private PdfImageResource? GetImageResource(DocImage img, out PdfImageData? data)
    {
        data = null;
        if (_imageCache.TryGetValue(img.Bytes, out var cached))
        {
            data = cached?.Data;
            return cached;
        }
        data = PdfImageEncoder.TryEncode(img.Bytes, img.ContentType);
        var res = data is null ? null : _pdf.AddImage(data);
        _imageCache[img.Bytes] = res;
        return res;
    }

    private void RenderImage(DocImage img)
    {
        var res = GetImageResource(img, out var data);
        var w = img.WidthPt;
        var h = img.HeightPt;
        if (w <= 0 || h <= 0)
        {
            if (data is not null) { w = data.Width * 0.75; h = data.Height * 0.75; }
            else { w = 100; h = 100; }
        }
        var maxH = _ph - _mt - _mb;
        var scale = Math.Min(1.0, Math.Min(_cw / w, maxH / h));
        w *= scale;
        h *= scale;

        var page = Reserve(h);
        var yb = _y - h;
        if (res is not null)
        {
            page.Image(res, _ml, yb, w, h);
        }
        else
        {
            page.FillRect(_ml, yb, w, h, 0.9);
            page.StrokeRect(_ml, yb, w, h, 0.5);
        }
        _y = yb - 6;
    }

    // ---- tables -------------------------------------------------------------------------------------------------

    private sealed record CellLayout(double X, double Width, List<LaidParagraph> Paragraphs, double Height);

    private double[] ColumnWidths(DocTable t)
    {
        var maxSpan = t.Rows.Select(r => r.Cells.Sum(c => c.GridSpan)).DefaultIfEmpty(0).Max();
        var cols = Math.Max(t.ColumnWidthsPt.Count, maxSpan);
        if (cols == 0) return [];
        var widths = new double[cols];
        for (var i = 0; i < cols; i++) widths[i] = i < t.ColumnWidthsPt.Count ? Math.Max(0, t.ColumnWidthsPt[i]) : 0;
        var known = widths.Where(w => w > 0).ToList();
        var fill = known.Count > 0 ? known.Average() : 1;
        for (var i = 0; i < cols; i++) if (widths[i] <= 0) widths[i] = fill;
        var sum = widths.Sum();
        var scale = _cw / sum;
        for (var i = 0; i < cols; i++) widths[i] *= scale;
        return widths;
    }

    private void RenderTable(DocTable t)
    {
        var widths = ColumnWidths(t);
        if (widths.Length == 0) return;

        foreach (var row in t.Rows)
        {
            var cells = new List<CellLayout>();
            var col = 0;
            double rowContentH = 0;
            foreach (var cell in row.Cells)
            {
                var span = Math.Min(cell.GridSpan, widths.Length - col);
                if (span <= 0) break;
                double x = _ml;
                for (var i = 0; i < col; i++) x += widths[i];
                double w = 0;
                for (var i = col; i < col + span; i++) w += widths[i];

                var inner = Math.Max(10, w - 2 * CellPadding);
                var paras = cell.Paragraphs.Select(p => _layouter.Layout(p, inner)).ToList();
                var h = paras.Sum(p => p.TotalHeight) + CellParagraphGap * Math.Max(0, paras.Count - 1);
                cells.Add(new CellLayout(x, w, paras, h));
                rowContentH = Math.Max(rowContentH, h);
                col += span;
            }
            if (cells.Count == 0) continue;

            var rowH = Math.Max(rowContentH, ParagraphLayouter.DefaultSize * ParagraphLayouter.LineFactor) + 2 * CellPadding;
            EnsurePage();
            if (rowH > _y - _mb && !AtTop)
            {
                _page = null;
                EnsurePage();
            }
            rowH = Math.Max(1, Math.Min(rowH, _y - _mb));

            var page = _page!;
            var rowBottom = _y - rowH;
            foreach (var c in cells)
            {
                page.StrokeRect(c.X, rowBottom, c.Width, rowH, 0.5);
                var lineTop = _y - CellPadding;
                foreach (var para in c.Paragraphs)
                {
                    foreach (var line in para.Lines)
                    {
                        if (lineTop - line.Height < rowBottom - 0.01) break;
                        LinePainter.Draw(_pdf, page, line, c.X + CellPadding, lineTop);
                        lineTop -= line.Height;
                    }
                    lineTop -= CellParagraphGap;
                }
            }
            _y = rowBottom;
        }
        _y -= 6;
    }
}
