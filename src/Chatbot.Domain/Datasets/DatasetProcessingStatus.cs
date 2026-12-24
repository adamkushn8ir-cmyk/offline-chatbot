namespace Chatbot.Domain.Datasets;

/// <summary>
/// Observable state of the import pipeline.
/// </summary>
/// <remarks>
/// The specification lists both <c>Status</c> and <c>ProcessingStatus</c> on the dataset.
/// Those would always have to be kept in lock-step, so they are modelled as this single
/// field plus <see cref="Dataset.FailureReason"/>. See docs/ARCHITECTURE.md.
/// </remarks>
public enum DatasetProcessingStatus
{
    /// <summary>Bytes accepted and persisted; nothing has been parsed yet.</summary>
    Uploaded = 0,

    /// <summary>Extraction, chunking, embedding or indexing is in progress.</summary>
    Processing = 1,

    /// <summary>Fully indexed and available as a knowledge source.</summary>
    Ready = 2,

    /// <summary>Processing failed; <see cref="Dataset.FailureReason"/> explains why.</summary>
    Failed = 3,
}
