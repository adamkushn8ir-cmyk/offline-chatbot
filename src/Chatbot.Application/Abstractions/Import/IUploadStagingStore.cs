namespace Chatbot.Application.Abstractions.Import;

/// <summary>
/// Temporary custody of uploaded bytes between the HTTP request and the background worker.
/// </summary>
/// <remarks>
/// Paths are derived solely from the dataset id, never from the user's file name, so path
/// traversal is not reachable from user input. Staged content is removed
/// once processing finishes, whether it succeeded or failed.
/// </remarks>
public interface IUploadStagingStore
{
    Task StoreAsync(Guid datasetId, Stream content, CancellationToken cancellationToken);

    /// <summary>Opens staged content for reading, or returns null when nothing is staged.</summary>
    Task<Stream?> OpenAsync(Guid datasetId, CancellationToken cancellationToken);

    Task DeleteAsync(Guid datasetId, CancellationToken cancellationToken);
}

/// <summary>
/// Hands a dataset to the background processing pipeline.
/// </summary>
/// <remarks>
/// Backed by an in-process queue today; the interface is what allows it to become an
/// out-of-process worker later without changing any caller.
/// </remarks>
public interface IImportScheduler
{
    ValueTask ScheduleAsync(Guid datasetId, CancellationToken cancellationToken);
}
