using Chatbot.Application.Routing;
using Chatbot.Domain.Conversations;

namespace Chatbot.Application.Chat;

/// <summary>
/// A request to answer one message.
/// </summary>
/// <remarks>
/// <see cref="Preference"/> and <see cref="DatasetIds"/> are preferences, not permissions. The
/// server decides the scope, re-derives the effective mode and intersects the dataset ids with
/// what the user actually owns, so nothing here can widen access.
/// </remarks>
/// <param name="DatasetIds">
/// Datasets the user picked by hand. Empty is the ordinary case: it means "you work out where to
/// look", not "answer from general knowledge" - that is what
/// <see cref="ChatModePreference.General"/> is for.
/// </param>
public sealed record SendMessageCommand(
    string Message,
    IReadOnlyCollection<Guid> DatasetIds,
    Guid? ConversationId,
    ChatModePreference Preference);

/// <summary>The outcome of a chat turn, including everything the UI needs to label the answer.</summary>
/// <param name="Routing">
/// Which datasets were consulted and why. Present even when nothing was searched, because "I
/// looked at your four files and none of them seemed to be about this" is a different and more
/// useful statement than silence.
/// </param>
public sealed record ChatResult(
    Guid ConversationId,
    string ConversationTitle,
    Guid MessageId,
    string Content,
    string ModelUsed,
    ChatMode Mode,
    AnswerOrigin Origin,
    bool IsOnline,
    IReadOnlyList<MessageCitation> Citations,
    DatasetRoute Routing,
    DateTimeOffset CreatedAt)
{
    /// <summary>
    /// Questions that could be asked next and would certainly be answered. Offered once, with
    /// the answer, and not kept with the conversation.
    /// </summary>
    public IReadOnlyList<string> Suggestions { get; init; } = [];
}

public interface IChatService
{
    Task<ChatResult> SendAsync(SendMessageCommand command, CancellationToken cancellationToken);
}
