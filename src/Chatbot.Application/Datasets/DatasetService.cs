using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Common;
using Chatbot.Domain.Datasets;
using Microsoft.Extensions.Logging;

namespace Chatbot.Application.Datasets;

public interface IDatasetService
{
    Task<IReadOnlyList<DatasetDto>> ListAsync(CancellationToken cancellationToken);

    Task<DatasetDto> GetAsync(Guid datasetId, CancellationToken cancellationToken);

    Task<DatasetStatusDto> GetStatusAsync(Guid datasetId, CancellationToken cancellationToken);

    Task<DatasetDto> RenameAsync(Guid datasetId, string name, string? description, CancellationToken cancellationToken);

    Task DeleteAsync(Guid datasetId, CancellationToken cancellationToken);
}

public sealed class DatasetService : IDatasetService
{
    private readonly IDatasetRepository _datasets;
    private readonly IUploadStagingStore _staging;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUserAccessor _currentUser;
    private readonly IClock _clock;
    private readonly ILogger<DatasetService> _logger;

    public DatasetService(
        IDatasetRepository datasets,
        IUploadStagingStore staging,
        IUnitOfWork unitOfWork,
        ICurrentUserAccessor currentUser,
        IClock clock,
        ILogger<DatasetService> logger)
    {
        _datasets = datasets;
        _staging = staging;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _clock = clock;
        _logger = logger;
    }

    public async Task<IReadOnlyList<DatasetDto>> ListAsync(CancellationToken cancellationToken)
    {
        var userId = _currentUser.RequireUserId();
        var datasets = await _datasets.ListAsync(userId, cancellationToken).ConfigureAwait(false);
        return [.. datasets.Select(ToDto)];
    }

    public async Task<DatasetDto> GetAsync(Guid datasetId, CancellationToken cancellationToken) =>
        ToDto(await RequireOwnedAsync(datasetId, cancellationToken).ConfigureAwait(false));

    public async Task<DatasetStatusDto> GetStatusAsync(Guid datasetId, CancellationToken cancellationToken)
    {
        var dataset = await RequireOwnedAsync(datasetId, cancellationToken).ConfigureAwait(false);

        return new DatasetStatusDto(
            dataset.Id,
            dataset.ProcessingStatus,
            dataset.RecordCount,
            dataset.DocumentCount,
            dataset.ChunkCount,
            dataset.FailureReason,
            dataset.IsQueryable,
            dataset.UpdatedAt);
    }

    public async Task<DatasetDto> RenameAsync(
        Guid datasetId,
        string name,
        string? description,
        CancellationToken cancellationToken)
    {
        var dataset = await RequireOwnedAsync(datasetId, cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InputValidationException("name", "A dataset name is required.");
        }

        if (name.Length > Dataset.MaxNameLength)
        {
            throw new InputValidationException(
                "name",
                $"A dataset name may not exceed {Dataset.MaxNameLength} characters.");
        }

        var now = _clock.UtcNow;
        dataset.Rename(name, now);
        dataset.Describe(description, now);

        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ToDto(dataset);
    }

    public async Task DeleteAsync(Guid datasetId, CancellationToken cancellationToken)
    {
        var userId = _currentUser.RequireUserId();

        var deleted = await _datasets.DeleteAsync(datasetId, userId, cancellationToken).ConfigureAwait(false);
        if (!deleted)
        {
            throw NotFound();
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Staged bytes are removed after the row is gone: if this throws, the user still sees
        // the dataset as deleted and the orphan is cleaned up on the next startup sweep.
        await _staging.DeleteAsync(datasetId, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Deleted dataset {DatasetId} and all derived documents and chunks.", datasetId);
    }

    private async Task<Dataset> RequireOwnedAsync(Guid datasetId, CancellationToken cancellationToken)
    {
        var userId = _currentUser.RequireUserId();
        return await _datasets.FindAsync(datasetId, userId, cancellationToken).ConfigureAwait(false) ?? throw NotFound();
    }

    internal static DatasetDto ToDto(Dataset dataset) =>
        new(
            dataset.Id,
            dataset.Name,
            dataset.Description,
            dataset.OriginalFileName,
            dataset.FileType,
            dataset.FileSizeBytes,
            dataset.ContentKind,
            dataset.ProcessingStatus,
            dataset.RecordCount,
            dataset.DocumentCount,
            dataset.ChunkCount,
            dataset.FailureReason,
            dataset.IsQueryable,
            dataset.CreatedAt,
            dataset.UpdatedAt);

    private static ResourceNotFoundException NotFound() =>
        new(ApplicationErrorCodes.DatasetNotFound, "The requested dataset could not be found.");
}
