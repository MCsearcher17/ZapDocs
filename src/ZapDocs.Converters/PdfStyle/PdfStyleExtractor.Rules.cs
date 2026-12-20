using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using ZapDocs.Core;

namespace ZapDocs.Converters.PdfStyle;

public static partial class PdfStyleExtractor
{
    /// <summary>Thicker shapes are boxes, not rules.</summary>
    private const double MaxRuleThickness = 1.6;

    /// <summary>Shorter strokes are tick marks or glyph-like pieces.</summary>
    private const double MinRuleLength = 2.5;

    /// <summary>
    /// Adds the thin horizontal strokes and filled bars of a page (LaTeX draws fraction bars and radical overlines as
    /// zero-height stroked lines or thin filled rectangles). Unreadable paths are logged and skipped.
    /// </summary>
    private static void ReadRules(Page page, int number, List<PdfHorizontalRule> rules)
    {
        try
        {
            foreach (var path in page.Paths)
            {
                if (!path.IsStroked && !path.IsFilled)
                    continue;
                foreach (var subpath in path)
                {
                    if (subpath.Commands.Any(c => c is PdfSubpath.BezierCurve))
                        continue;
                    if (subpath.GetBoundingRectangle() is not { } b || double.IsNaN(b.Width) || double.IsNaN(b.Height))
                        continue;
                    if (b.Height > MaxRuleThickness || b.Width < MinRuleLength)
                        continue;
                    rules.Add(new PdfHorizontalRule(number, b.Left, b.Right, (b.Top + b.Bottom) / 2));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Style extraction: could not read the vector paths of page {number}: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
