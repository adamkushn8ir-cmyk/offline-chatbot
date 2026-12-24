using Chatbot.Domain.Common;

namespace Chatbot.Domain.Datasets;

/// <summary>
/// A single imported user file and everything derived from it. The dataset is the
/// isolation boundary for retrieval: every search is scoped by <see cref="Entity.Id"/>
/// and by <see cref="UserId"/>.
/// </summary>
public sealed class Dataset : Entity
{
    public const int MaxNameLength = 120;
    public const int MaxDescriptionLength = 500;

    private readonly List<Document> _documents = [];

    private Dataset(
        Guid id,
        Guid userId,
        string name,
        string? description,
        string originalFileName,
        SourceFileType fileType,
        long fileSizeBytes,
        string contentHash,
        DatasetContentKind contentKind,
        DateTimeOffset createdAt)
        : base(id)
    {
        UserId = userId;
        Name = name;
        Description = description;
        OriginalFileName = originalFileName;
        FileType = fileType;
        FileSizeBytes = fileSizeBytes;
        ContentHash = contentHash;
        ContentKind = contentKind;
        CreatedAt = createdAt;
        UpdatedAt = createdAt;
        ProcessingStatus = DatasetProcessingStatus.Uploaded;
    }

    /// <summary>Owning user. Never nullable - an orphaned dataset would be unreachable and unauditable.</summary>
    public Guid UserId { get; private set; }

    public string Name { get; private set; }

    public string? Description { get; private set; }

    /// <summary>
    /// The name the user's file had on their machine, stored for display only.
    /// It is sanitised on the way in and never used to build a filesystem path.
    /// </summary>
    public string OriginalFileName { get; private set; }

    public SourceFileType FileType { get; private set; }

    public long FileSizeBytes { get; private set; }

    /// <summary>SHA-256 of the uploaded bytes. Lets us detect duplicate imports without keeping the file.</summary>
    public string ContentHash { get; private set; }

    public DatasetContentKind ContentKind { get; private set; }

    public DatasetProcessingStatus ProcessingStatus { get; private set; }

    /// <summary>Rows for tabular sources, extracted documents/pages for prose sources.</summary>
    public int RecordCount { get; private set; }

    public int DocumentCount { get; private set; }

    public int ChunkCount { get; private set; }

    /// <summary>User-safe explanation of a failed import. Never contains a stack trace.</summary>
    public string? FailureReason { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? ProcessingStartedAt { get; private set; }

    public DateTimeOffset? ProcessingCompletedAt { get; private set; }

    /// <summary>
    /// What was learned about this dataset's content at import, used to decide whether a question
    /// is about it. Empty until the dataset has been processed.
    /// </summary>
    public DatasetProfile Profile { get; private set; } = DatasetProfile.Empty;

    public IReadOnlyCollection<Document> Documents => _documents.AsReadOnly();

    public static Dataset Create(
        Guid id,
        Guid userId,
        string name,
        string? description,
        string originalFileName,
        SourceFileType fileType,
        long fileSizeBytes,
        string contentHash,
        DatasetContentKind contentKind,
        DateTimeOffset utcNow)
    {
        if (userId == Guid.Empty)
        {
            throw new DomainException(DomainErrorCodes.InvalidIdentifier, "A dataset must belong to a user.");
        }

        if (fileSizeBytes <= 0)
        {
            throw new DomainException(DomainErrorCodes.InvalidDocument, "An imported file must not be empty.");
        }

        return new Dataset(
            id,
            userId,
            ValidateName(name),
            ValidateDescription(description),
            string.IsNullOrWhiteSpace(originalFileName) ? "upload" : originalFileName.Trim(),
            fileType,
            fileSizeBytes,
            contentHash,
            contentKind,
            utcNow);
    }

    public void Rename(string name, DateTimeOffset utcNow)
    {
        Name = ValidateName(name);
        UpdatedAt = utcNow;
    }

    public void Describe(string? description, DateTimeOffset utcNow)
    {
        Description = ValidateDescription(description);
        UpdatedAt = utcNow;
    }

    public void MarkProcessing(DateTimeOffset utcNow)
    {
        // Re-processing a Ready dataset is allowed (a re-index), but a deleted or in-flight
        // dataset must not be started twice - that would double-index every chunk.
        if (ProcessingStatus == DatasetProcessingStatus.Processing)
        {
            throw new DomainException(
                DomainErrorCodes.InvalidDatasetTransition,
                "The dataset is already being processed.");
        }

        ProcessingStatus = DatasetProcessingStatus.Processing;
        ProcessingStartedAt = utcNow;
        ProcessingCompletedAt = null;
        FailureReason = null;
        UpdatedAt = utcNow;
    }

    public void MarkReady(int recordCount, int documentCount, int chunkCount, DateTimeOffset utcNow)
    {
        if (ProcessingStatus != DatasetProcessingStatus.Processing)
        {
            throw new DomainException(
                DomainErrorCodes.InvalidDatasetTransition,
                $"A dataset can only become ready from '{DatasetProcessingStatus.Processing}', not '{ProcessingStatus}'.");
        }

        RecordCount = recordCount;
        DocumentCount = documentCount;
        ChunkCount = chunkCount;
        ProcessingStatus = DatasetProcessingStatus.Ready;
        ProcessingCompletedAt = utcNow;
        FailureReason = null;
        UpdatedAt = utcNow;
    }

    /// <summary>
    /// Records what was learned about this dataset's content during import, so that a question
    /// can later be routed to it without the user naming it.
    /// </summary>
    /// <remarks>
    /// Set during processing, before the dataset becomes queryable. A dataset with no profile is
    /// still perfectly usable - routing simply falls back to searching it alongside the others
    /// rather than being able to choose it deliberately - so a failure to build one must never
    /// fail the import.
    /// </remarks>
    public void SetProfile(DatasetProfile profile, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(profile);

        Profile = profile;
        UpdatedAt = utcNow;
    }

    /// <summary>
    /// Records a failed import. <paramref name="reason"/> must already be a user-safe message:
    /// callers translate exceptions before calling this and log the raw exception server-side.
    /// </summary>
    public void MarkFailed(string reason, DateTimeOffset utcNow)
    {
        ProcessingStatus = DatasetProcessingStatus.Failed;
        FailureReason = string.IsNullOrWhiteSpace(reason) ? "The import could not be completed." : reason.Trim();
        ProcessingCompletedAt = utcNow;
        UpdatedAt = utcNow;
    }

    /// <summary>True when the dataset can be used as a knowledge source for retrieval.</summary>
    public bool IsQueryable => ProcessingStatus == DatasetProcessingStatus.Ready && ChunkCount > 0;

    /// <summary>
    /// Ownership check used by every application-layer operation that touches a dataset.
    /// Kept in the domain so no use case can forget the rule.
    /// </summary>
    public void EnsureOwnedBy(Guid userId)
    {
        if (UserId != userId)
        {
            throw new DomainException(DomainErrorCodes.DatasetNotOwned, "The dataset does not belong to the current user.");
        }
    }

    private static string ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException(DomainErrorCodes.InvalidDatasetName, "A dataset name is required.");
        }

        var trimmed = name.Trim();
        if (trimmed.Length > MaxNameLength)
        {
            throw new DomainException(
                DomainErrorCodes.InvalidDatasetName,
                $"A dataset name may not exceed {MaxNameLength} characters.");
        }

        return trimmed;
    }

    private static string? ValidateDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var trimmed = description.Trim();
        if (trimmed.Length > MaxDescriptionLength)
        {
            throw new DomainException(
                DomainErrorCodes.InvalidDatasetName,
                $"A dataset description may not exceed {MaxDescriptionLength} characters.");
        }

        return trimmed;
    }
}
