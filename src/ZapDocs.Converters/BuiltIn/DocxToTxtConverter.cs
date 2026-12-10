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
        var total = Math.Max(1, model.Blocks.Count);
        for (var i = 0; i < model.Blocks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            switch (model.Blocks[i])
            {
                case DocParagraph p:
                    AppendParagraph(sb, p);
                    break;
                case DocTable t:
                    foreach (var row in t.Rows)
                        AppendLine(sb, string.Join("\t", row.Cells.Select(CellText)));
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
        var text = p.PlainText.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
            AppendLine(sb, (i == 0 ? prefix : string.Empty) + lines[i]);
    }

    private static string CellText(DocCell cell) =>
        string.Join(" ", cell.Paragraphs
            .Select(p => p.PlainText.Replace("\r", string.Empty).Replace('\n', ' ').Replace('\t', ' '))
            .Where(s => s.Length > 0));

    private static void AppendLine(StringBuilder sb, string line) => sb.Append(line).Append("\r\n");
}
