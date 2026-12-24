using Chatbot.Application.Abstractions.Retrieval;
using Chatbot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Chatbot.Infrastructure.Retrieval;

internal sealed class DatasetRowReader(ChatbotDbContext context) : IDatasetRowReader
{
    public async Task<IReadOnlyList<DatasetRow>?> ReadAllAsync(
        Guid datasetId,
        int maximumRows,
        CancellationToken cancellationToken)
    {
        if (datasetId == Guid.Empty)
        {
            throw new ArgumentException("A dataset must be named.", nameof(datasetId));
        }

        // One more than the limit is requested, so "exactly full" and "cut short" can be told apart.
        var rows = await (
            from chunk in context.DocumentChunks.AsNoTracking()
            join document in context.Documents.AsNoTracking() on chunk.DocumentId equals document.Id
            where chunk.DatasetId == datasetId && chunk.RowNumber != null
            orderby document.Ordinal, chunk.Sequence
            select new DatasetRow(
                chunk.Id,
                chunk.DocumentId,
                document.Title,
                document.SourceReference,
                chunk.RowNumber!.Value,
                chunk.SectionTitle,
                chunk.Content))
            .Take(maximumRows + 1)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows.Count > maximumRows ? null : rows;
    }
}
