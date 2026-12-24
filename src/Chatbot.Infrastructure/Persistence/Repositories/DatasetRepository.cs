using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Domain.Datasets;
using Microsoft.EntityFrameworkCore;

namespace Chatbot.Infrastructure.Persistence.Repositories;

internal sealed class DatasetRepository(ChatbotDbContext context) : IDatasetRepository
{
    public Task<Dataset?> FindAsync(Guid datasetId, Guid userId, CancellationToken cancellationToken) =>
        context.Datasets.FirstOrDefaultAsync(d => d.Id == datasetId && d.UserId == userId, cancellationToken);

    /// <summary>
    /// Used by the background worker, which runs outside any request and therefore has no
    /// current user. Ownership was already established when the upload was accepted, and this
    /// method is not reachable from any HTTP endpoint.
    /// </summary>
    public Task<Dataset?> FindForProcessingAsync(Guid datasetId, CancellationToken cancellationToken) =>
        context.Datasets.FirstOrDefaultAsync(d => d.Id == datasetId, cancellationToken);

    public async Task<IReadOnlyList<Dataset>> ListAsync(Guid userId, CancellationToken cancellationToken) =>
        await context.Datasets
            .AsNoTracking()
            .Where(d => d.UserId == userId)
            .OrderByDescending(d => d.CreatedAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// The gate for every retrieval. Returning only the rows that match on id, owner and
    /// readiness means an unauthorised id simply drops out of the scope rather than being
    /// checked separately somewhere downstream.
    /// </summary>
    public async Task<IReadOnlyList<Dataset>> GetQueryableAsync(
        IReadOnlyCollection<Guid> datasetIds,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (datasetIds.Count == 0)
        {
            return [];
        }

        var ids = datasetIds.Distinct().ToArray();

        return await context.Datasets
            .AsNoTracking()
            .Where(d => ids.Contains(d.Id)
                && d.UserId == userId
                && d.ProcessingStatus == DatasetProcessingStatus.Ready
                && d.ChunkCount > 0)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<Dataset?> FindByContentHashAsync(string contentHash, Guid userId, CancellationToken cancellationToken) =>
        context.Datasets
            .AsNoTracking()
            .FirstOrDefaultAsync(
                d => d.UserId == userId
                    && d.ContentHash == contentHash
                    && d.ProcessingStatus != DatasetProcessingStatus.Failed,
                cancellationToken);

    public void Add(Dataset dataset) => context.Datasets.Add(dataset);

    public async Task<bool> DeleteAsync(Guid datasetId, Guid userId, CancellationToken cancellationToken)
    {
        var dataset = await context.Datasets
            .FirstOrDefaultAsync(d => d.Id == datasetId && d.UserId == userId, cancellationToken)
            .ConfigureAwait(false);

        if (dataset is null)
        {
            return false;
        }

        // Documents and chunks are removed by the cascade, so deleting a dataset really does
        // remove every trace of the user's imported content.
        context.Datasets.Remove(dataset);
        return true;
    }
}
