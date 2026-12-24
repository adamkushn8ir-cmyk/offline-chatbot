namespace Chatbot.Application.Abstractions.Import;

/// <summary>
/// Gatekeeper for every uploaded file. Runs before a single byte is
/// persisted or parsed.
/// </summary>
public interface IUploadValidator
{
    /// <summary>
    /// Validates size, extension, declared content type and magic bytes.
    /// </summary>
    /// <param name="content">
    /// Seekable stream positioned at zero. The validator reads the header and rewinds it.
    /// </param>
    Task<UploadValidationResult> ValidateAsync(
        UploadDescriptor descriptor,
        Stream content,
        CancellationToken cancellationToken);
}

/// <param name="FileName">The client-supplied name. Untrusted: used only after sanitisation.</param>
/// <param name="DeclaredContentType">The client-supplied MIME type. Untrusted, cross-checked against content.</param>
/// <param name="SizeInBytes">Length reported by the transport.</param>
public sealed record UploadDescriptor(string FileName, string? DeclaredContentType, long SizeInBytes);

public sealed record UploadValidationResult
{
    private UploadValidationResult(bool isValid, string? errorCode, string? message, string? extension, string? safeFileName)
    {
        IsValid = isValid;
        ErrorCode = errorCode;
        Message = message;
        Extension = extension;
        SafeFileName = safeFileName;
    }

    public bool IsValid { get; }

    public string? ErrorCode { get; }

    /// <summary>User-safe explanation of the rejection.</summary>
    public string? Message { get; }

    /// <summary>Normalised extension including the leading dot, e.g. <c>.csv</c>.</summary>
    public string? Extension { get; }

    /// <summary>
    /// Display-safe file name with any directory component and control character removed.
    /// Never used to construct a filesystem path.
    /// </summary>
    public string? SafeFileName { get; }

    public static UploadValidationResult Valid(string extension, string safeFileName) =>
        new(true, null, null, extension, safeFileName);

    public static UploadValidationResult Invalid(string errorCode, string message) =>
        new(false, errorCode, message, null, null);
}
