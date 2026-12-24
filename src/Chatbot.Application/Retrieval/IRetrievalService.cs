namespace Chatbot.Application.Retrieval;

/// <summary>
/// Resolves a question into grounded context drawn only from datasets the caller owns.
/// </summary>
public interface IRetrievalService
{
    /// <param name="requestedDatasetIds">Datasets the client asked for. Ownership is re-checked here.</param>
    /// <param name="userId">The authenticated user, taken from the request context and never from the payload.</param>
    Task<RetrievedContext> RetrieveAsync(
        string question,
        IReadOnlyCollection<Guid> requestedDatasetIds,
        Guid userId,
        CancellationToken cancellationToken);
}
