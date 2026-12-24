using Chatbot.Domain.Datasets;

namespace Chatbot.Application.Abstractions.Persistence;

/// <summary>
/// Bulk write path used only by the import pipeline.
/// </summary>
/// <remarks>
/// Separate from <see cref="IDatasetRepository"/> on purpose. Ingestion writes tens of
/// thousands of chunks in batches and must not accumulate tracked state, whereas the
/// repository serves ordinary request-scoped reads and updates. Mixing the two would force
/// one of them to carry the other's costs.
/// </remarks>
public interface IDatasetIngestionStore
{
    Task AddDocumentAsync(Document document, CancellationToken cancellationToken);

    /// <summary>Inserts a batch of chunks and releases any state tracked for them.</summary>
    Task AddChunksAsync(IReadOnlyList<DocumentChunk> chunks, CancellationToken cancellationToken);

    /// <summary>Removes every document and chunk for a dataset, so a re-import cannot double-index.</summary>
    Task ClearAsync(Guid datasetId, CancellationToken cancellationToken);
}
