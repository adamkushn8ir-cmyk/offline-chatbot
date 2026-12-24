using Chatbot.Domain.Common;

namespace Chatbot.Domain.Datasets;

/// <summary>
/// The unit of retrieval. Carries enough provenance to build an
/// honest citation, and denormalises <see cref="DatasetId"/> so that every vector or
/// keyword search can be filtered by dataset in a single indexed predicate.
/// </summary>
public sealed class DocumentChunk : Entity
{
    public const int MaxContentLength = 8_000;

    private DocumentChunk(
        Guid id,
        Guid datasetId,
        Guid documentId,
        string content,
        int sequence,
        int? pageNumber,
        int? rowNumber,
        string? sectionTitle)
        : base(id)
    {
        DatasetId = datasetId;
        DocumentId = documentId;
        Content = content;
        Sequence = sequence;
        PageNumber = pageNumber;
        RowNumber = rowNumber;
        SectionTitle = sectionTitle;
    }

    /// <summary>
    /// Denormalised from <see cref="Document"/> on purpose: dataset isolation is enforced
    /// by an indexed <c>WHERE DatasetId = ...</c> on this table, with no join to get it wrong.
    /// </summary>
    public Guid DatasetId { get; private set; }

    public Guid DocumentId { get; private set; }

    public string Content { get; private set; }

    /// <summary>Zero-based position of this chunk within its document.</summary>
    public int Sequence { get; private set; }

    /// <summary>Set for paginated sources (PDF). Renders as "Page 12" in a citation.</summary>
    public int? PageNumber { get; private set; }

    /// <summary>Set for tabular sources (CSV/XLSX). Renders as "Row 143" in a citation.</summary>
    public int? RowNumber { get; private set; }

    /// <summary>Nearest heading, when the extractor could determine one.</summary>
    public string? SectionTitle { get; private set; }

    /// <summary>
    /// Unit-length embedding vector. Stored alongside the chunk so a dataset-scoped query
    /// reads content and vector in one pass. Null until the embedding stage completes.
    /// </summary>
    public float[]? Embedding { get; private set; }

    /// <summary>
    /// Identifies which embedding model produced <see cref="Embedding"/>. Vectors from
    /// different models are not comparable, so retrieval filters on this.
    /// </summary>
    public string? EmbeddingModel { get; private set; }

    /// <summary>Token estimate used to budget the prompt context window.</summary>
    public int ApproximateTokenCount { get; private set; }

    /// <summary>
    /// Creates a chunk. Public for the same reason as <see cref="Document.Create"/>: the
    /// import pipeline builds chunks in batches for bulk insertion.
    /// </summary>
    public static DocumentChunk Create(
        Guid id,
        Guid datasetId,
        Guid documentId,
        string content,
        int sequence,
        int? pageNumber,
        int? rowNumber,
        string? sectionTitle)
    {
        if (datasetId == Guid.Empty || documentId == Guid.Empty)
        {
            throw new DomainException(DomainErrorCodes.InvalidIdentifier, "A chunk must belong to a dataset and a document.");
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            throw new DomainException(DomainErrorCodes.InvalidChunk, "A chunk must contain text.");
        }

        var trimmed = content.Trim();
        if (trimmed.Length > MaxContentLength)
        {
            trimmed = trimmed[..MaxContentLength];
        }

        return new DocumentChunk(id, datasetId, documentId, trimmed, sequence, pageNumber, rowNumber, sectionTitle)
        {
            // Rough heuristic (~4 characters per token) - good enough for budgeting, and it
            // avoids taking a tokeniser dependency in the domain.
            ApproximateTokenCount = Math.Max(1, trimmed.Length / 4),
        };
    }

    public void AssignEmbedding(float[] embedding, string embeddingModel)
    {
        ArgumentNullException.ThrowIfNull(embedding);

        if (embedding.Length == 0)
        {
            throw new DomainException(DomainErrorCodes.InvalidChunk, "An embedding must not be empty.");
        }

        if (string.IsNullOrWhiteSpace(embeddingModel))
        {
            throw new DomainException(DomainErrorCodes.InvalidChunk, "An embedding must record which model produced it.");
        }

        Embedding = embedding;
        EmbeddingModel = embeddingModel;
    }
}
