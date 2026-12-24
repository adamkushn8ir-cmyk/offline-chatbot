using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Domain.Conversations;
using Microsoft.EntityFrameworkCore;

namespace Chatbot.Infrastructure.Persistence.Repositories;

/// <summary>
/// Every query filters on both the conversation id and the owning user id. The user id is not
/// an optional extra predicate - it is what makes a guessed identifier useless.
/// </summary>
internal sealed class ConversationRepository(ChatbotDbContext context) : IConversationRepository
{
    public Task<Conversation?> FindAsync(Guid conversationId, Guid userId, CancellationToken cancellationToken) =>
        context.Conversations
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.UserId == userId, cancellationToken);

    public Task<Conversation?> FindWithMessagesAsync(
        Guid conversationId,
        Guid userId,
        CancellationToken cancellationToken) =>
        context.Conversations
            .Include(c => c.Messages.OrderBy(m => m.CreatedAt))
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.UserId == userId, cancellationToken);

    public async Task<IReadOnlyList<Message>> GetRecentMessagesAsync(
        Guid conversationId,
        Guid userId,
        int limit,
        CancellationToken cancellationToken)
    {
        // Take the newest rows in the database, then flip to chronological order in memory:
        // ordering ascending and taking the last N would have to read the whole thread.
        var newestFirst = await context.Messages
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId
                && context.Conversations.Any(c => c.Id == conversationId && c.UserId == userId))
            .OrderByDescending(m => m.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        newestFirst.Reverse();
        return newestFirst;
    }

    public async Task<IReadOnlyList<ConversationSummary>> ListAsync(
        Guid userId,
        int skip,
        int take,
        CancellationToken cancellationToken) =>
        await context.Conversations
            .AsNoTracking()
            .Where(c => c.UserId == userId)
            .OrderByDescending(c => c.UpdatedAt)
            .Skip(skip)
            .Take(take)
            .Select(c => new ConversationSummary(
                c.Id,
                c.Title,
                c.CreatedAt,
                c.UpdatedAt,
                c.Messages.Count,
                c.ActiveDatasetIds))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public Task<int> CountAsync(Guid userId, CancellationToken cancellationToken) =>
        context.Conversations.CountAsync(c => c.UserId == userId, cancellationToken);

    public void Add(Conversation conversation) => context.Conversations.Add(conversation);

    public async Task<bool> DeleteAsync(Guid conversationId, Guid userId, CancellationToken cancellationToken)
    {
        var conversation = await context.Conversations
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.UserId == userId, cancellationToken)
            .ConfigureAwait(false);

        if (conversation is null)
        {
            return false;
        }

        // Messages go with it through the cascade configured on the relationship.
        context.Conversations.Remove(conversation);
        return true;
    }
}
