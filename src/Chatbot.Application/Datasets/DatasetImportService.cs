using System.Security.Cryptography;
using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Common;
using Chatbot.Domain.Datasets;
using Microsoft.Extensions.Logging;

namespace Chatbot.Application.Datasets;

public interface IDatasetImportService
{
    Task<DatasetImportResult> ImportAsync(DatasetUploadRequest request, CancellationToken cancellationToken);

    /// <summary>Extensions the server will accept, for the client's import screen.</summary>
    IReadOnlyCollection<string> SupportedExtensions { get; }
}

/// <summary>
/// Accepts an upload, validates it, stages the bytes and hands the dataset to the background
/// pipeline.
/// </summary>
/// <remarks>
/// This deliberately does no parsing. The HTTP request returns as soon as the bytes are safely
/// stored, so a large import cannot hold a request open.
/// </remarks>
public sealed class DatasetImportService : IDatasetImportService
{
    private readonly IUploadValidator _validator;
    private readonly IFileTypeResolver _fileTypeResolver;
    private readonly IImporterRegistry _importers;
    private readonly IDatasetRepository _datasets;
    private readonly IUploadStagingStore _staging;
    private readonly IImportScheduler _scheduler;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUserAccessor _currentUser;
    private readonly IClock _clock;
    private readonly ILogger<DatasetImportService> _logger;

    public DatasetImportService(
        IUploadValidator validator,
        IFileTypeResolver fileTypeResolver,
        IImporterRegistry importers,
        IDatasetRepository datasets,
        IUploadStagingStore staging,
        IImportScheduler scheduler,
        IUnitOfWork unitOfWork,
        ICurrentUserAccessor currentUser,
        IClock clock,
        ILogger<DatasetImportService> logger)
    {
        _validator = validator;
        _fileTypeResolver = fileTypeResolver;
        _importers = importers;
        _datasets = datasets;
        _staging = staging;
        _scheduler = scheduler;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _clock = clock;
        _logger = logger;
    }

    public IReadOnlyCollection<string> SupportedExtensions => _importers.SupportedExtensions;

    public async Task<DatasetImportResult> ImportAsync(
        DatasetUploadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var userId = _currentUser.RequireUserId();

        var validation = await _validator
            .ValidateAsync(
                new UploadDescriptor(request.FileName, request.ContentType, request.SizeInBytes),
                request.Content,
                cancellationToken)
            .ConfigureAwait(false);

        if (!validation.IsValid)
        {
            _logger.LogInformation(
                "Rejected upload for user {UserId}: {ErrorCode}.",
                userId,
                validation.ErrorCode);

            throw new UploadRejectedException(validation.ErrorCode!, validation.Message!);
        }

        var extension = validation.Extension!;
        var safeFileName = validation.SafeFileName!;

        if (!_fileTypeResolver.TryResolve(extension, out var fileType))
        {
            throw new UploadRejectedException(
                ApplicationErrorCodes.UnsupportedFileType,
                $"Files of type '{extension}' are not supported.");
        }

        var contentHash = await ComputeHashAsync(request.Content, cancellationToken).ConfigureAwait(false);

        var duplicate = await _datasets.FindByContentHashAsync(contentHash, userId, cancellationToken).ConfigureAwait(false);
        if (duplicate is not null)
        {
            // Explicit, not silent: re-processing identical bytes would cost minutes and add nothing.
            throw new ConflictException(
                ApplicationErrorCodes.Conflict,
                $"This file has already been imported as '{duplicate.Name}'.");
        }

        var now = _clock.UtcNow;
        var dataset = Dataset.Create(
            Guid.CreateVersion7(),
            userId,
            string.IsNullOrWhiteSpace(request.Name) ? DeriveName(safeFileName) : request.Name,
            request.Description,
            safeFileName,
            fileType,
            request.SizeInBytes,
            contentHash,
            InferContentKind(fileType),
            now);

        _datasets.Add(dataset);

        // Stage before committing: if staging fails the transaction is never committed, so we
        // never end up with a dataset row whose bytes are missing.
        request.Content.Position = 0;
        await _staging.StoreAsync(dataset.Id, request.Content, cancellationToken).ConfigureAwait(false);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await _staging.DeleteAsync(dataset.Id, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        await _scheduler.ScheduleAsync(dataset.Id, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Accepted dataset {DatasetId} ({FileType}, {SizeBytes} bytes) for user {UserId}; queued for processing.",
            dataset.Id,
            fileType,
            request.SizeInBytes,
            userId);

        return new DatasetImportResult(
            dataset.Id,
            dataset.ProcessingStatus,
            "Upload accepted. Processing has started.");
    }

    /// <summary>
    /// Hashes the uploaded bytes so an identical re-import can be detected without keeping
    /// the original file around.
    /// </summary>
    private static async Task<string> ComputeHashAsync(Stream content, CancellationToken cancellationToken)
    {
        content.Position = 0;
        var hash = await SHA256.HashDataAsync(content, cancellationToken).ConfigureAwait(false);
        content.Position = 0;
        return Convert.ToHexStringLower(hash);
    }

    private static string DeriveName(string safeFileName)
    {
        var withoutExtension = Path.GetFileNameWithoutExtension(safeFileName);
        if (string.IsNullOrWhiteSpace(withoutExtension))
        {
            return "Imported data";
        }

        var spaced = withoutExtension.Replace('_', ' ').Replace('-', ' ').Trim();
        if (spaced.Length == 0)
        {
            return "Imported data";
        }

        var name = char.ToUpperInvariant(spaced[0]) + spaced[1..];
        return name.Length > Dataset.MaxNameLength ? name[..Dataset.MaxNameLength] : name;
    }

    private static DatasetContentKind InferContentKind(SourceFileType fileType) => fileType switch
    {
        SourceFileType.Csv or SourceFileType.Xlsx or SourceFileType.Json => DatasetContentKind.Records,
        _ => DatasetContentKind.Documents,
    };
}

/// <summary>An upload that failed validation. The message is safe to show the user.</summary>
public sealed class UploadRejectedException(string code, string message)
    : ApplicationErrorException(code, message);
