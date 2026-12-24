using Chatbot.Domain.Common;

namespace Chatbot.Domain.Datasets;

/// <summary>
/// A logical unit inside a dataset: one PDF/DOCX/TXT file, one worksheet, or one
/// table for a CSV. Chunks hang off documents so a citation can name a real source.
/// </summary>
public sealed class Document : Entity
{
    public const int MaxTitleLength = 300;

    private readonly List<DocumentChunk> _chunks = [];

    private Document(Guid id, Guid datasetId, string title, string sourceReference, int? pageCount, int ordinal)
        : base(id)
    {
        DatasetId = datasetId;
        Title = title;
        SourceReference = sourceReference;
        PageCount = pageCount;
        Ordinal = ordinal;
    }

    public Guid DatasetId { get; private set; }

    /// <summary>Human-readable name shown in citations, e.g. <c>BusinessPlan.pdf</c> or <c>Sheet1</c>.</summary>
    public string Title { get; private set; }

    /// <summary>
    /// The original file name this content came from. Together with a chunk's page or row
    /// number this produces the citation text shown under an answer.
    /// </summary>
    public string SourceReference { get; private set; }

    public int? PageCount { get; private set; }

    /// <summary>Position within the dataset, so documents render in a stable order.</summary>
    public int Ordinal { get; private set; }

    public IReadOnlyCollection<DocumentChunk> Chunks => _chunks.AsReadOnly();

    /// <summary>
    /// Creates a document. Public because the import pipeline composes documents and chunks
    /// directly for bulk insertion rather than through the dataset's tracked collections;
    /// the invariants enforced here are the same either way.
    /// </summary>
    public static Document Create(Guid id, Guid datasetId, string title, string sourceReference, int? pageCount, int ordinal)
    {
        if (datasetId == Guid.Empty)
        {
            throw new DomainException(DomainErrorCodes.InvalidIdentifier, "A document must belong to a dataset.");
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            throw new DomainException(DomainErrorCodes.InvalidDocument, "A document title is required.");
        }

        var trimmed = title.Trim();
        if (trimmed.Length > MaxTitleLength)
        {
            trimmed = trimmed[..MaxTitleLength];
        }

        return new Document(id, datasetId, trimmed, sourceReference, pageCount, ordinal);
    }

}
