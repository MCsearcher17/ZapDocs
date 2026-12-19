using System.Text;
using ZapDocs.Core;

namespace ZapDocs.Converters.BuiltIn;

/// <summary>Built-in DOCX → TXT engine (UTF-8 with BOM, CRLF line endings). Does not need Word.</summary>
public sealed class DocxToTxtConverter : IConverter
{
    private static readonly string[] Inputs = [".docx"];

    public string Id => "docx-txt-builtin";
    public string EngineName => "ZapDocs";
    public EngineKind Engine => EngineKind.BuiltIn;
    public string TargetFormat => Formats.Txt;
    public IReadOnlyList<string> InputExtensions => Inputs;
    public string OutputExtension => ".txt";
    public int Priority => 10;

    public bool IsAvailable() => true;

    public Task ConvertAsync(string inputPath, string outputPath, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() =>
        {
            var model = DocxReader.Read(inputPath, cancellationToken);
            var text = Render(model, progress, cancellationToken);
            DocxOutput.WriteAtomic(outputPath, tmp => File.WriteAllText(tmp, text, new UTF8Encoding(true)));
        }, cancellationToken);
    }

    private static string Render(DocModel model, IProgress<double>? progress, CancellationToken ct)
    {
        var sb = new StringBuilder();
        // Footnotes and endnotes follow the body text (like Word's own "Plain Text" export); headers,
        // footers and comments are not part of the text flow and are left out.
        var blocks = model.Blocks.Concat(model.NotesAsBlocks()).ToList();
        var total = Math.Max(1, blocks.Count);
        for (var i = 0; i < blocks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            switch (blocks[i])
            {
                case DocParagraph p:
                    AppendParagraph(sb, p);
                    break;
                case DocTable t:
                    foreach (var row in t.Rows)
                        AppendLine(sb, RowText(row));
                    break;
                case DocPageBreak:
                    sb.Append("\r\n");
                    break;
            }
            progress?.Report((i + 1) / (double)total);
        }
        return sb.ToString();
    }

    private static void AppendParagraph(StringBuilder sb, DocParagraph p)
    {
        var prefix = string.Empty;
        if (p.List is { } list)
        {
            prefix = new string(' ', 2 * Math.Max(0, list.Level));
            if (list.Marker.Length > 0) prefix += list.Marker + " ";
        }
        var text = Clean(p.PlainText.Replace("\r\n", "\n").Replace('\r', '\n'));
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
            AppendLine(sb, (i == 0 ? prefix : string.Empty) + lines[i]);
    }

    /// <summary>Cells separated by tabs; a cell merged across N columns adds N-1 extra tabs so columns stay aligned.</summary>
    private static string RowText(DocRow row) =>
        string.Join("\t", row.Cells.Select(c => CellText(c) + new string('\t', Math.Max(0, c.GridSpan - 1))));

    private static string CellText(DocCell cell) =>
        string.Join(" ", cell.Paragraphs
            .Select(p => Clean(p.PlainText.Replace("\r", string.Empty).Replace('\n', ' ').Replace('\t', ' ')))
            .Where(s => s.Length > 0));

    /// <summary>Drops control characters (other than tab and line feed) that some generators put in w:t.</summary>
    private static string Clean(string s)
    {
        if (!s.Any(c => char.IsControl(c) && c != '\t' && c != '\n')) return s;
        return new string(s.Where(c => !char.IsControl(c) || c == '\t' || c == '\n').ToArray());
    }

    private static void AppendLine(StringBuilder sb, string line) => sb.Append(line).Append("\r\n");
}
