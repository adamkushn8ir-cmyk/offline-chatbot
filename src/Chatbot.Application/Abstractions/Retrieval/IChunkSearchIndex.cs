namespace Chatbot.Application.Abstractions.Retrieval;

/// <summary>
/// Dataset-scoped search over indexed chunks.
/// </summary>
/// <remarks>
/// There is deliberately no "search everything" overload. The only entry point requires a
/// non-empty dataset id set, so an unrestricted global search over user data is not
/// expressible through this interface.
/// </remarks>
public interface IChunkSearchIndex
{
    Task<IReadOnlyList<ScoredChunk>> SearchAsync(ChunkSearchQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// A retrieval request. Construction validates the dataset scope, so an empty or defaulted
/// query cannot reach the database.
/// </summary>
public sealed record ChunkSearchQuery
{
    public ChunkSearchQuery(
        IReadOnlyCollection<Guid> datasetIds,
        string queryText,
        float[] queryEmbedding,
        string embeddingModel,
        int topK)
    {
        ArgumentNullException.ThrowIfNull(datasetIds);
        ArgumentNullException.ThrowIfNull(queryEmbedding);
        ArgumentException.ThrowIfNullOrWhiteSpace(queryText);
        ArgumentException.ThrowIfNullOrWhiteSpace(embeddingModel);
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);

        if (datasetIds.Count == 0)
        {
            throw new ArgumentException(
                "Retrieval must be scoped to at least one dataset; a global search over user data is not permitted.",
                nameof(datasetIds));
        }

        if (datasetIds.Any(id => id == Guid.Empty))
        {
            throw new ArgumentException("Dataset scope contains an empty identifier.", nameof(datasetIds));
        }

        DatasetIds = [.. datasetIds.Distinct()];
        QueryText = queryText;
        QueryEmbedding = queryEmbedding;
        EmbeddingModel = embeddingModel;
        TopK = topK;
    }

    /// <summary>Datasets the caller has already verified the current user owns.</summary>
    public IReadOnlyList<Guid> DatasetIds { get; }

    /// <summary>Raw query text, used for the lexical half of hybrid retrieval.</summary>
    public string QueryText { get; }

    /// <summary>
    /// Single words worth matching on their own: those in the question and those related to them.
    /// Used only to fill in behind the literal matches, never to outrank one.
    /// </summary>
    public IReadOnlyList<string> ExpandedTerms { get; init; } = [];

    public float[] QueryEmbedding { get; }

    /// <summary>Only chunks embedded by this model are comparable to <see cref="QueryEmbedding"/>.</summary>
    public string EmbeddingModel { get; }

    public int TopK { get; }
}

/// <summary>
/// A retrieved chunk with the provenance needed to cite it.
/// </summary>
public sealed record ScoredChunk(
    Guid ChunkId,
    Guid DatasetId,
    string DatasetName,
    Guid DocumentId,
    string DocumentTitle,
    string SourceFile,
    int? PageNumber,
    int? RowNumber,
    string? SectionTitle,
    string Content,
    int ApproximateTokenCount,
    double Score);
