namespace ZapDocs.Core;

/// <summary>Language-neutral error codes. The UI maps each code to a localized message ("Error_&lt;Code&gt;").</summary>
public enum ConversionErrorCode
{
    Unknown,
    InputNotFound,
    UnsupportedConversion,
    NoEngineAvailable,
    EncryptedPdf,
    ScannedPdfNeedsOcr,
    FileLocked,
    CorruptFile,
    EngineFailed,
    OutputWriteFailed,
}

/// <summary>Expected conversion failure with a code the UI can translate.</summary>
public sealed class ConversionException : Exception
{
    public ConversionErrorCode Code { get; }

    public ConversionException(ConversionErrorCode code, string message, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
    }
}
