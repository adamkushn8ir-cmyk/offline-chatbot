using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Common;
using Chatbot.Infrastructure.Import;
using Chatbot.UnitTests.TestSupport;
using NSubstitute;

namespace Chatbot.UnitTests.Import;

/// <summary>
/// Upload validation.
/// </summary>
/// <remarks>
/// Each test covers a check that the others do not: an oversized file, a name that tries to
/// escape a directory, an extension with no importer, and content that does not match the
/// extension it claims. Together they are the reason an uploaded file can be parsed at all.
/// </remarks>
public sealed class UploadValidatorTests
{
    private static readonly string[] Supported = [".csv", ".txt", ".pdf", ".docx"];

    [Fact]
    public async Task ValidateAsync_WithAnEmptyFile_IsRejected()
    {
        var result = await Validate("notes.txt", [], declaredSize: 0);

        Assert.False(result.IsValid);
        Assert.Equal(ApplicationErrorCodes.EmptyFile, result.ErrorCode);
    }

    [Fact]
    public async Task ValidateAsync_WithAFileOverTheLimit_IsRejected()
    {
        var validator = CreateValidator(maxFileSizeInBytes: 100);
        var content = new MemoryStream("hello"u8.ToArray());

        var result = await validator.ValidateAsync(
            new UploadDescriptor("notes.txt", "text/plain", SizeInBytes: 5_000),
            content,
            CancellationToken.None);

        Assert.False(result.IsValid);
        Assert.Equal(ApplicationErrorCodes.FileTooLarge, result.ErrorCode);
    }

    [Fact]
    public async Task ValidateAsync_WithAnUnsupportedExtension_IsRejected()
    {
        var result = await Validate("payload.exe", "MZ\u0090"u8.ToArray());

        Assert.False(result.IsValid);
        Assert.Equal(ApplicationErrorCodes.UnsupportedFileType, result.ErrorCode);
    }

    [Fact]
    public async Task ValidateAsync_WithNoExtension_IsRejected()
    {
        var result = await Validate("README", "hello"u8.ToArray());

        Assert.False(result.IsValid);
        Assert.Equal(ApplicationErrorCodes.UnsupportedFileType, result.ErrorCode);
    }

    /// <summary>
    /// The declared content type says text and the extension says CSV, but the bytes are an ELF
    /// header. Trusting either of the first two would let a binary reach a parser.
    /// </summary>
    [Fact]
    public async Task ValidateAsync_WhenTheContentContradictsTheExtension_IsRejected()
    {
        var elfHeader = new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 0x02, 0x01, 0x01, 0x00 };

        var result = await Validate("harmless.csv", elfHeader);

        Assert.False(result.IsValid);
        Assert.Equal(ApplicationErrorCodes.InvalidFileContent, result.ErrorCode);
    }

    [Fact]
    public async Task ValidateAsync_WithAPdfExtensionButNoPdfHeader_IsRejected()
    {
        var result = await Validate("report.pdf", "This is not a PDF at all."u8.ToArray());

        Assert.False(result.IsValid);
        Assert.Equal(ApplicationErrorCodes.InvalidFileContent, result.ErrorCode);
    }

    [Fact]
    public async Task ValidateAsync_WithARealPdfHeader_IsAccepted()
    {
        var result = await Validate("report.pdf", "%PDF-1.7\n%..."u8.ToArray());

        Assert.True(result.IsValid);
        Assert.Equal(".pdf", result.Extension);
    }

    [Fact]
    public async Task ValidateAsync_WithAValidCsv_IsAcceptedAndNormalisesTheExtension()
    {
        var result = await Validate("Expenses.CSV", "Date,Amount\n2026-01-01,10\n"u8.ToArray());

        Assert.True(result.IsValid);
        Assert.Equal(".csv", result.Extension);
        Assert.Equal("Expenses.CSV", result.SafeFileName);
    }

    [Theory]
    [InlineData("../../../../etc/passwd.csv", "passwd.csv")]
    [InlineData("..\\..\\Windows\\System32\\config.csv", "config.csv")]
    [InlineData("/absolute/path/data.csv", "data.csv")]
    [InlineData("C:\\Users\\alice\\data.csv", "data.csv")]
    public void SanitiseFileName_DiscardsEveryDirectoryComponent(string input, string expected) =>
        Assert.Equal(expected, UploadValidator.SanitiseFileName(input));

    [Fact]
    public void SanitiseFileName_StripsControlCharacters()
    {
        // A newline in a file name is how a log line gets forged.
        var sanitised = UploadValidator.SanitiseFileName("bad\r\nname\u0000.csv");

        Assert.Equal("badname.csv", sanitised);
    }

    [Fact]
    public void SanitiseFileName_TruncatesALongNameButKeepsTheExtension()
    {
        var sanitised = UploadValidator.SanitiseFileName($"{new string('a', 500)}.csv");

        Assert.NotNull(sanitised);
        Assert.EndsWith(".csv", sanitised, StringComparison.Ordinal);
        Assert.True(sanitised.Length <= 200);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("...")]
    [InlineData("/")]
    public void SanitiseFileName_WithNothingUsable_ReturnsNull(string input) =>
        Assert.Null(UploadValidator.SanitiseFileName(input));

    private static async Task<UploadValidationResult> Validate(
        string fileName,
        byte[] content,
        long? declaredSize = null)
    {
        var validator = CreateValidator();
        using var stream = new MemoryStream(content);

        return await validator.ValidateAsync(
            new UploadDescriptor(fileName, "text/plain", declaredSize ?? content.Length),
            stream,
            CancellationToken.None);
    }

    private static UploadValidator CreateValidator(long maxFileSizeInBytes = 25 * 1024 * 1024)
    {
        var importers = Substitute.For<IImporterRegistry>();
        importers.SupportedExtensions.Returns(Supported);

        return new UploadValidator(
            TestOptions.Import(options => options.MaxFileSizeInBytes = maxFileSizeInBytes),
            importers);
    }
}
