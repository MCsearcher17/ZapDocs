namespace ZapDocs.Converters;

/// <summary>
/// Serialises all PdfPig work in the process. PdfPig 0.1.14 is not reliably thread-safe when several documents are
/// parsed at the same time: under parallel load a page intermittently fails with
/// "Could not find the font with name /Fxx in the resource store" although the same file reads fine on its own.
/// ZapDocs converts one file at a time, so the lock costs nothing in the app; it matters for tests and tools.
/// Use with <c>lock (PdfPigGate.Sync) { … }</c> around opening a document and everything read from it.
/// </summary>
internal static class PdfPigGate
{
    /// <summary>The process-wide lock object (re-entrant, like every <c>lock</c>).</summary>
    public static readonly object Sync = new();
}
