using Chatbot.Domain.Datasets;

namespace Chatbot.Application.Abstractions.Persistence;

public interface IDatasetRepository
{
    Task<Dataset?> FindAsync(Guid datasetId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Loads a dataset by id alone, for the background worker which has no request user.</summary>
    Task<Dataset?> FindForProcessingAsync(Guid datasetId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Dataset>> ListAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns the subset of <paramref name="datasetIds"/> that exist, belong to
    /// <paramref name="userId"/> and are ready to query. This is the single gate every
    /// retrieval path goes through.
    /// </summary>
    Task<IReadOnlyList<Dataset>> GetQueryableAsync(
        IReadOnlyCollection<Guid> datasetIds,
        Guid userId,
        CancellationToken cancellationToken);

    Task<Dataset?> FindByContentHashAsync(string contentHash, Guid userId, CancellationToken cancellationToken);

    void Add(Dataset dataset);

    Task<bool> DeleteAsync(Guid datasetId, Guid userId, CancellationToken cancellationToken);
}
