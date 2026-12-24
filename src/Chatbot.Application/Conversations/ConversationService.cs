using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Common;
using Chatbot.Domain.Conversations;
using Microsoft.Extensions.Logging;

namespace Chatbot.Application.Conversations;

public interface IConversationService
{
    Task<PagedResult<ConversationListItemDto>> ListAsync(int skip, int take, CancellationToken cancellationToken);

    Task<ConversationDetailDto> GetAsync(Guid conversationId, CancellationToken cancellationToken);

    Task DeleteAsync(Guid conversationId, CancellationToken cancellationToken);

    Task<ConversationListItemDto> RenameAsync(Guid conversationId, string title, CancellationToken cancellationToken);
}

/// <summary>
/// Read and lifecycle operations for conversations. Every call resolves the user from the
/// request context and passes it into the repository, so ownership is enforced by the query
/// rather than by a check that could be skipped.
/// </summary>
public sealed class ConversationService : IConversationService
{
    private const int MaxPageSize = 100;

    private readonly IConversationRepository _conversations;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUserAccessor _currentUser;
    private readonly IClock _clock;
    private readonly ILogger<ConversationService> _logger;

    public ConversationService(
        IConversationRepository conversations,
        IUnitOfWork unitOfWork,
        ICurrentUserAccessor currentUser,
        IClock clock,
        ILogger<ConversationService> logger)
    {
        _conversations = conversations;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _clock = clock;
        _logger = logger;
    }

    public async Task<PagedResult<ConversationListItemDto>> ListAsync(
        int skip,
        int take,
        CancellationToken cancellationToken)
    {
        var userId = _currentUser.RequireUserId();

        var normalisedSkip = Math.Max(0, skip);
        var normalisedTake = Math.Clamp(take <= 0 ? 30 : take, 1, MaxPageSize);

        var items = await _conversations
            .ListAsync(userId, normalisedSkip, normalisedTake, cancellationToken)
            .ConfigureAwait(false);

        var total = await _conversations.CountAsync(userId, cancellationToken).ConfigureAwait(false);

        return new PagedResult<ConversationListItemDto>(
            [.. items.Select(c => new ConversationListItemDto(
                c.Id, c.Title, c.CreatedAt, c.UpdatedAt, c.MessageCount, c.ActiveDatasetIds))],
            total,
            normalisedSkip,
            normalisedTake);
    }

    public async Task<ConversationDetailDto> GetAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var userId = _currentUser.RequireUserId();

        var conversation = await _conversations
            .FindWithMessagesAsync(conversationId, userId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw NotFound();

        return new ConversationDetailDto(
            conversation.Id,
            conversation.Title,
            conversation.CreatedAt,
            conversation.UpdatedAt,
            conversation.ActiveDatasetIds,
            [.. conversation.Messages
                .Where(m => m.Role != MessageRole.System)
                .Select(ToDto)]);
    }

    public async Task DeleteAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        var userId = _currentUser.RequireUserId();

        var deleted = await _conversations.DeleteAsync(conversationId, userId, cancellationToken).ConfigureAwait(false);
        if (!deleted)
        {
            throw NotFound();
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Deleted conversation {ConversationId}.", conversationId);
    }

    public async Task<ConversationListItemDto> RenameAsync(
        Guid conversationId,
        string title,
        CancellationToken cancellationToken)
    {
        var userId = _currentUser.RequireUserId();

        if (string.IsNullOrWhiteSpace(title))
        {
            throw new InputValidationException("title", "A conversation title is required.");
        }

        if (title.Length > Conversation.MaxTitleLength)
        {
            throw new InputValidationException(
                "title",
                $"A conversation title may not exceed {Conversation.MaxTitleLength} characters.");
        }

        var conversation = await _conversations.FindAsync(conversationId, userId, cancellationToken).ConfigureAwait(false)
            ?? throw NotFound();

        conversation.Rename(title, _clock.UtcNow);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new ConversationListItemDto(
            conversation.Id,
            conversation.Title,
            conversation.CreatedAt,
            conversation.UpdatedAt,
            conversation.Messages.Count,
            conversation.ActiveDatasetIds);
    }

    internal static MessageDto ToDto(Message message) =>
        new(
            message.Id,
            message.Role,
            message.Content,
            message.CreatedAt,
            message.ModelUsed,
            message.Mode,
            message.Origin,
            [.. message.Citations.Select(ToDto)]);

    internal static CitationDto ToDto(MessageCitation citation) =>
        new(
            citation.DatasetId,
            citation.DatasetName,
            citation.DocumentId,
            citation.ChunkId,
            citation.SourceFile,
            citation.PageNumber,
            citation.RowNumber,
            citation.SectionTitle,
            citation.Excerpt,
            citation.ToDisplayString());

    private static ResourceNotFoundException NotFound() =>
        new(ApplicationErrorCodes.ConversationNotFound, "The requested conversation could not be found.");
}
