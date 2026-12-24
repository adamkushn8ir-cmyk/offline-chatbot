using Chatbot.Application.Abstractions.Persistence;

namespace Chatbot.Infrastructure.Persistence;

internal sealed class UnitOfWork(ChatbotDbContext context) : IUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken) =>
        context.SaveChangesAsync(cancellationToken);
}
