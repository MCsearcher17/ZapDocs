using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ZapDocs.Core;

namespace ZapDocs.Converters.Word;

/// <summary>Shared open → save → move pipeline used by all Word converters.</summary>
[SupportedOSPlatform("windows")]
internal static class WordConversion
{
    /// <summary>
    /// Opens <paramref name="input"/> in Word, lets <paramref name="save"/> write it to a temp file next to
    /// <paramref name="output"/>, closes the document, optionally post-processes the temp file with
    /// <paramref name="postProcess"/> (plain file work, runs off the Word thread after the document is closed) and
    /// moves the temp file onto <paramref name="output"/>.
    /// </summary>
    public static async Task RunAsync(
        string input,
        string output,
        IProgress<double>? progress,
        CancellationToken ct,
        TimeSpan timeout,
        bool pdfInput,
        Action<dynamic, string> save,
        Action<string>? postProcess = null)
    {
        ct.ThrowIfCancellationRequested();
        var dir = Path.GetDirectoryName(Path.GetFullPath(output)) ?? ".";
        var tmp = Path.Combine(dir,
            Path.GetFileNameWithoutExtension(output) + ".zapdocs-tmp-" + Guid.NewGuid().ToString("N") + Path.GetExtension(output));

        try
        {
            await Task.Run(() => CheckInput(input), ct).ConfigureAwait(false);
            if (pdfInput)
                WordPdfPrompt.EnsureSuppressed(WordHost.Instance.Version);

            await WordHost.Instance.RunAsync(app =>
            {
                ct.ThrowIfCancellationRequested();
                object? doc = null;
                try
                {
                    doc = OpenDocument(app, input);
                    progress?.Report(0.1);

                    ct.ThrowIfCancellationRequested();
                    save(doc, tmp);
                    progress?.Report(0.9);
                }
                finally
                {
                    CloseDocument(doc);
                }
            }, timeout, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            if (postProcess != null)
                await Task.Run(() => postProcess(tmp), ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            File.Move(tmp, output, overwrite: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ConversionException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw MapError(ex, pdfInput, input);
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    private static object OpenDocument(dynamic app, string path)
    {
        var bogusPassword = "zd-" + Guid.NewGuid().ToString("N");
        dynamic docs = app.Documents;
        try
        {
            // Documents.Open(FileName, ConfirmConversions, ReadOnly, AddToRecentFiles, PasswordDocument,
            //   PasswordTemplate, Revert, WritePasswordDocument, WritePasswordTemplate, Format, Encoding,
            //   Visible, OpenAndRepair, DocumentDirection, NoEncodingDialog)
            object doc = docs.Open(
                path,
                false,
                true,
                false,
                bogusPassword,
                Type.Missing,
                false,
                Type.Missing,
                Type.Missing,
                Type.Missing,
                Type.Missing,
                false,
                false,
                Type.Missing,
                true);
            return doc;
        }
        finally
        {
            WordHost.Release((object)docs);
        }
    }

    private static void CloseDocument(object? doc)
    {
        if (doc is null)
            return;
        try
        {
            dynamic d = doc;
            d.Close(0); // wdDoNotSaveChanges
        }
        catch (Exception ex)
        {
            Log.Warn($"Closing Word document failed: {ex.Message}");
        }
        finally
        {
            WordHost.Release(doc);
        }
    }

    private static void CheckInput(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (FileNotFoundException ex)
        {
            throw new ConversionException(ConversionErrorCode.InputNotFound, $"Input file not found: {path}", ex);
        }
        catch (DirectoryNotFoundException ex)
        {
            throw new ConversionException(ConversionErrorCode.InputNotFound, $"Input file not found: {path}", ex);
        }
        catch (IOException ex) when (IsSharingViolation(ex))
        {
            throw new ConversionException(ConversionErrorCode.FileLocked, "The file is in use by another program.", ex);
        }
    }

    private static bool IsSharingViolation(Exception ex)
    {
        var code = ex.HResult & 0xFFFF;
        return code is 32 or 33;
    }

    private static Exception MapError(Exception ex, bool pdfInput, string input)
    {
        if (ex is IOException io && IsSharingViolation(io))
            return new ConversionException(ConversionErrorCode.FileLocked, "The file is in use by another program.", ex);

        if (ex is COMException com)
        {
            var hr = unchecked((uint)com.HResult);
            var msg = (com.Message ?? string.Empty).ToLowerInvariant();
            var passwordWording = hr == 0x800A1520
                || msg.Contains("password") || msg.Contains("encrypt")
                || msg.Contains("şifre") || msg.Contains("parola")
                || msg.Contains("kennwort") || msg.Contains("mot de passe") || msg.Contains("contraseña");
            if (passwordWording)
            {
                return pdfInput
                    ? new ConversionException(ConversionErrorCode.EncryptedPdf, "The PDF is password-protected.", ex)
                    : new ConversionException(ConversionErrorCode.EngineFailed, "The document is password-protected or encrypted.", ex);
            }

            if ((hr & 0xFFFF) is 32 or 33)
                return new ConversionException(ConversionErrorCode.FileLocked, "The file is in use by another program.", ex);

            return new ConversionException(ConversionErrorCode.EngineFailed,
                "Microsoft Word could not convert the file: " + com.Message, ex);
        }

        return new ConversionException(ConversionErrorCode.EngineFailed,
            "Microsoft Word failed: " + ex.Message, ex);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Warn($"Could not delete temp file '{path}': {ex.Message}"); }
    }
}
