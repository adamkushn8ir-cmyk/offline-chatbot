using Chatbot.Domain.Conversations;

namespace Chatbot.Application.Conversations;

public sealed record ConversationListItemDto(
    Guid Id,
    string Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int MessageCount,
    IReadOnlyList<Guid> ActiveDatasetIds);

public sealed record ConversationDetailDto(
    Guid Id,
    string Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<Guid> ActiveDatasetIds,
    IReadOnlyList<MessageDto> Messages);

public sealed record MessageDto(
    Guid Id,
    MessageRole Role,
    string Content,
    DateTimeOffset CreatedAt,
    string? ModelUsed,
    ChatMode? Mode,
    AnswerOrigin? Origin,
    IReadOnlyList<CitationDto> Citations);

public sealed record CitationDto(
    Guid DatasetId,
    string DatasetName,
    Guid DocumentId,
    Guid ChunkId,
    string SourceFile,
    int? PageNumber,
    int? RowNumber,
    string? SectionTitle,
    string Excerpt,
    string Display);

/// <summary>A page of results together with the total, so the client can render paging honestly.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Skip, int Take);
