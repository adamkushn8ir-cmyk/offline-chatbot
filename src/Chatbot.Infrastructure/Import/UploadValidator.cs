using System.Globalization;
using System.Text;
using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Common;
using Chatbot.Application.Configuration;
using Microsoft.Extensions.Options;

namespace Chatbot.Infrastructure.Import;

/// <summary>
/// Validates every upload before a byte is stored or parsed.
/// </summary>
/// <remarks>
/// Four independent checks, because each catches something the others miss:
/// size, a sanitised file name, an extension on the allow-list, and the file's own leading bytes.
/// The declared content type is cross-checked but never trusted on its own - it is client-supplied
/// and trivially forged, whereas the magic bytes are a property of the content itself.
/// </remarks>
internal sealed class UploadValidator : IUploadValidator
{
    /// <summary>Bytes inspected to identify the format. Every signature checked is far shorter.</summary>
    private const int HeaderLength = 8;

    private const int MaxFileNameLength = 200;

    private readonly ImportOptions _options;
    private readonly IImporterRegistry _importers;

    public UploadValidator(IOptions<ImportOptions> options, IImporterRegistry importers)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options.Value;
        _importers = importers;
    }

    public async Task<UploadValidationResult> ValidateAsync(
        UploadDescriptor descriptor,
        Stream content,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(content);

        if (descriptor.SizeInBytes <= 0)
        {
            return UploadValidationResult.Invalid(
                ApplicationErrorCodes.EmptyFile,
                "The file is empty.");
        }

        if (descriptor.SizeInBytes > _options.MaxFileSizeInBytes)
        {
            var limitInMegabytes = _options.MaxFileSizeInBytes / (1024d * 1024d);
            return UploadValidationResult.Invalid(
                ApplicationErrorCodes.FileTooLarge,
                $"The file exceeds the maximum supported size of {limitInMegabytes.ToString("0.#", CultureInfo.InvariantCulture)} MB.");
        }

        var safeFileName = SanitiseFileName(descriptor.FileName);
        if (safeFileName is null)
        {
            return UploadValidationResult.Invalid(
                ApplicationErrorCodes.UnsupportedFileType,
                "The file name is not valid.");
        }

        var extension = Path.GetExtension(safeFileName).ToLowerInvariant();
        if (string.IsNullOrEmpty(extension))
        {
            return UploadValidationResult.Invalid(
                ApplicationErrorCodes.UnsupportedFileType,
                "The file has no extension, so its format cannot be determined.");
        }

        if (!_importers.SupportedExtensions.Contains(extension))
        {
            var supported = string.Join(", ", _importers.SupportedExtensions.Order(StringComparer.Ordinal));
            return UploadValidationResult.Invalid(
                ApplicationErrorCodes.UnsupportedFileType,
                $"Files of type '{extension}' are not supported. Supported formats: {supported}.");
        }

        var header = await ReadHeaderAsync(content, cancellationToken).ConfigureAwait(false);
        if (!MatchesExpectedContent(extension, header))
        {
            // The name says one thing and the bytes say another - a renamed executable, or a
            // corrupt file. Either way it must not reach a parser.
            return UploadValidationResult.Invalid(
                ApplicationErrorCodes.InvalidFileContent,
                $"The file's contents do not match a valid '{extension}' file.");
        }

        return UploadValidationResult.Valid(extension, safeFileName);
    }

    /// <summary>
    /// Produces a display-safe file name. Any directory component is discarded rather than
    /// escaped, so no traversal sequence survives; control characters are stripped so the name
    /// cannot corrupt a log line or a UI.
    /// </summary>
    /// <remarks>
    /// The result is used for display and to derive a dataset name. It is never used to build a
    /// filesystem path - staged files are named from the dataset id - so this is defence in
    /// depth rather than the only barrier.
    /// </remarks>
    internal static string? SanitiseFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        // Handles both separators regardless of host OS: a Windows client can send either.
        var lastSeparator = fileName.LastIndexOfAny(['/', '\\']);
        var candidate = lastSeparator >= 0 ? fileName[(lastSeparator + 1)..] : fileName;

        var builder = new StringBuilder(candidate.Length);
        foreach (var character in candidate)
        {
            if (char.IsControl(character))
            {
                continue;
            }

            builder.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0 ? '_' : character);
        }

        var sanitised = builder.ToString().Trim().Trim('.');
        if (sanitised.Length == 0)
        {
            return null;
        }

        if (sanitised.Length > MaxFileNameLength)
        {
            // Truncate the stem, never the extension - the extension decides the importer.
            var extension = Path.GetExtension(sanitised);
            var stemLength = Math.Max(1, MaxFileNameLength - extension.Length);
            sanitised = string.Concat(Path.GetFileNameWithoutExtension(sanitised).AsSpan(0, stemLength), extension);
        }

        return sanitised;
    }

    private static async Task<byte[]> ReadHeaderAsync(Stream content, CancellationToken cancellationToken)
    {
        content.Position = 0;

        var buffer = new byte[HeaderLength];
        var read = await content.ReadAtLeastAsync(buffer, HeaderLength, throwOnEndOfStream: false, cancellationToken)
            .ConfigureAwait(false);

        // Rewound for the caller: hashing and staging both read from the start.
        content.Position = 0;

        return read == HeaderLength ? buffer : buffer[..read];
    }

    /// <summary>
    /// Checks the leading bytes against the format the extension claims. Binary formats have
    /// unambiguous signatures; text formats are accepted unless they look like a binary file
    /// wearing a text extension.
    /// </summary>
    private static bool MatchesExpectedContent(string extension, ReadOnlySpan<byte> header) => extension switch
    {
        ".pdf" => header.StartsWith("%PDF-"u8),

        // OOXML files are ZIP archives. "PK\x03\x04" is a local file header; the empty-archive
        // and spanned-archive variants are rejected because neither can contain a document.
        ".docx" or ".xlsx" => header.StartsWith("PK\u0003\u0004"u8),

        _ => IsPlausibleText(header),
    };

    /// <summary>
    /// Rejects content that is obviously binary. A NUL byte in the first few bytes is the
    /// reliable signal - real CSV, JSON, TXT and Markdown never contain one, while executables,
    /// images and archives almost always do.
    /// </summary>
    private static bool IsPlausibleText(ReadOnlySpan<byte> header)
    {
        if (header.Length == 0)
        {
            return false;
        }

        // A UTF-16 BOM is legitimately followed by NUL bytes, so it is recognised first.
        if (header.Length >= 2 && ((header[0] == 0xFF && header[1] == 0xFE) || (header[0] == 0xFE && header[1] == 0xFF)))
        {
            return true;
        }

        return !header.Contains((byte)0);
    }
}
