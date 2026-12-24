using Chatbot.Domain.Common;

namespace Chatbot.Domain.Conversations;

/// <summary>
/// One turn in a conversation.
/// </summary>
public sealed class Message : Entity
{
    public const int MaxContentLength = 32_000;

    private readonly List<MessageCitation> _citations = [];

    private Message(
        Guid id,
        Guid conversationId,
        MessageRole role,
        string content,
        DateTimeOffset createdAt)
        : base(id)
    {
        ConversationId = conversationId;
        Role = role;
        Content = content;
        CreatedAt = createdAt;
    }

    public Guid ConversationId { get; private set; }

    public MessageRole Role { get; private set; }

    public string Content { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Identifier of the model that produced this message; null for user messages.</summary>
    public string? ModelUsed { get; private set; }

    /// <summary>Null for user messages; always set for assistant messages.</summary>
    public ChatMode? Mode { get; private set; }

    public AnswerOrigin? Origin { get; private set; }

    /// <summary>Sources actually retrieved for this answer. Empty for general-knowledge replies.</summary>
    public IReadOnlyList<MessageCitation> Citations => _citations.AsReadOnly();

    public static Message FromUser(Guid id, Guid conversationId, string content, DateTimeOffset utcNow) =>
        new(id, conversationId, MessageRole.User, ValidateContent(content), utcNow);

    public static Message FromSystem(Guid id, Guid conversationId, string content, DateTimeOffset utcNow) =>
        new(id, conversationId, MessageRole.System, ValidateContent(content), utcNow);

    public static Message FromAssistant(
        Guid id,
        Guid conversationId,
        string content,
        string modelUsed,
        ChatMode mode,
        AnswerOrigin origin,
        IEnumerable<MessageCitation> citations,
        DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(citations);

        var message = new Message(id, conversationId, MessageRole.Assistant, ValidateContent(content), utcNow)
        {
            ModelUsed = modelUsed,
            Mode = mode,
            Origin = origin,
        };

        message._citations.AddRange(citations);

        // An answer cannot claim to come from imported data if nothing was retrieved.
        // Catching this here means a provider bug can never surface as a fabricated attribution.
        if (origin != AnswerOrigin.GeneralKnowledge && message._citations.Count == 0)
        {
            message.Origin = AnswerOrigin.GeneralKnowledge;
        }

        return message;
    }

    private static string ValidateContent(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new DomainException(DomainErrorCodes.InvalidMessageContent, "A message must not be empty.");
        }

        var trimmed = content.Trim();
        return trimmed.Length > MaxContentLength ? trimmed[..MaxContentLength] : trimmed;
    }
}
