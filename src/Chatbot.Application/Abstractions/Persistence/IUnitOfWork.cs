namespace Chatbot.Application.Abstractions.Persistence;

/// <summary>
/// Commits the changes tracked by the repositories in a single transaction.
/// Application services decide the transaction boundary; Infrastructure decides how it works.
/// </summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}
