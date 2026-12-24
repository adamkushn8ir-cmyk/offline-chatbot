using Chatbot.Domain.Conversations;

namespace Chatbot.Application.Abstractions.Persistence;

/// <summary>
/// Every method takes the owning <c>userId</c> so ownership is part of the query itself
/// rather than a check a caller might forget.
/// </summary>
public interface IConversationRepository
{
    /// <summary>Loads a conversation without its messages - enough to check ownership and update metadata.</summary>
    Task<Conversation?> FindAsync(Guid conversationId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Loads a conversation with all messages and their citations, ordered oldest first.</summary>
    Task<Conversation?> FindWithMessagesAsync(Guid conversationId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Most recent messages of a conversation, oldest first, for building chat history.</summary>
    Task<IReadOnlyList<Message>> GetRecentMessagesAsync(
        Guid conversationId,
        Guid userId,
        int limit,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ConversationSummary>> ListAsync(
        Guid userId,
        int skip,
        int take,
        CancellationToken cancellationToken);

    Task<int> CountAsync(Guid userId, CancellationToken cancellationToken);

    void Add(Conversation conversation);

    Task<bool> DeleteAsync(Guid conversationId, Guid userId, CancellationToken cancellationToken);
}

/// <summary>Projection used by the conversation list; avoids loading message bodies.</summary>
public sealed record ConversationSummary(
    Guid Id,
    string Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int MessageCount,
    IReadOnlyList<Guid> ActiveDatasetIds);
