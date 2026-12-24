using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Domain.Datasets;
using Microsoft.EntityFrameworkCore;

namespace Chatbot.Infrastructure.Persistence.Repositories;

/// <summary>
/// Bulk ingestion path for the import pipeline.
/// </summary>
/// <remarks>
/// Each batch is saved and then detached. Without the detach, importing a large file would
/// keep every chunk in the change tracker and make each subsequent save progressively slower,
/// which is exactly what must not happen.
/// </remarks>
internal sealed class DatasetIngestionStore(ChatbotDbContext context) : IDatasetIngestionStore
{
    public async Task AddDocumentAsync(Document document, CancellationToken cancellationToken)
    {
        context.Documents.Add(document);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        context.Entry(document).State = EntityState.Detached;
    }

    public async Task AddChunksAsync(IReadOnlyList<DocumentChunk> chunks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(chunks);

        if (chunks.Count == 0)
        {
            return;
        }

        context.DocumentChunks.AddRange(chunks);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        foreach (var chunk in chunks)
        {
            context.Entry(chunk).State = EntityState.Detached;
        }
    }

    /// <summary>
    /// Removes previously indexed content so a re-import replaces rather than duplicates.
    /// Uses a set-based delete: loading a few hundred thousand chunks just to delete them
    /// would be pointless work.
    /// </summary>
    public async Task ClearAsync(Guid datasetId, CancellationToken cancellationToken)
    {
        await context.DocumentChunks
            .Where(c => c.DatasetId == datasetId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        await context.Documents
            .Where(d => d.DatasetId == datasetId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
