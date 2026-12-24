using Chatbot.Domain.Common;

namespace Chatbot.Domain.Conversations;

/// <summary>
/// A chat thread owned by one user.
/// </summary>
public sealed class Conversation : Entity
{
    public const int MaxTitleLength = 120;

    /// <summary>Length of the first user message used to auto-title an untitled conversation.</summary>
    private const int AutoTitleLength = 60;

    private readonly List<Message> _messages = [];
    private readonly List<Guid> _activeDatasetIds = [];

    private Conversation(Guid id, Guid userId, string title, DateTimeOffset createdAt)
        : base(id)
    {
        UserId = userId;
        Title = title;
        CreatedAt = createdAt;
        UpdatedAt = createdAt;
    }

    public Guid UserId { get; private set; }

    public string Title { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Datasets the user last selected for this thread. This is a UI convenience only -
    /// the server re-validates ownership on every request and never trusts it for
    /// authorisation.
    /// </summary>
    public IReadOnlyList<Guid> ActiveDatasetIds => _activeDatasetIds.AsReadOnly();

    public IReadOnlyList<Message> Messages => _messages.AsReadOnly();

    public static Conversation Start(Guid id, Guid userId, string? title, DateTimeOffset utcNow)
    {
        if (userId == Guid.Empty)
        {
            throw new DomainException(DomainErrorCodes.InvalidIdentifier, "A conversation must belong to a user.");
        }

        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? "New conversation" : Truncate(title.Trim());
        return new Conversation(id, userId, resolvedTitle, utcNow);
    }

    public void Rename(string title, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new DomainException(DomainErrorCodes.InvalidConversationTitle, "A conversation title is required.");
        }

        Title = Truncate(title.Trim());
        UpdatedAt = utcNow;
    }

    public void SetActiveDatasets(IEnumerable<Guid> datasetIds, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(datasetIds);

        _activeDatasetIds.Clear();
        _activeDatasetIds.AddRange(datasetIds.Where(id => id != Guid.Empty).Distinct());
        UpdatedAt = utcNow;
    }

    public Message AddUserMessage(Guid messageId, string content, DateTimeOffset utcNow)
    {
        var message = Message.FromUser(messageId, Id, content, utcNow);
        _messages.Add(message);

        // The first thing the user says becomes the thread title, which is what makes the
        // conversation list readable without asking them to name anything.
        if (Title == "New conversation")
        {
            Title = Truncate(message.Content);
        }

        UpdatedAt = utcNow;
        return message;
    }

    public Message AddAssistantMessage(
        Guid messageId,
        string content,
        string modelUsed,
        ChatMode mode,
        AnswerOrigin origin,
        IEnumerable<MessageCitation> citations,
        DateTimeOffset utcNow)
    {
        var message = Message.FromAssistant(messageId, Id, content, modelUsed, mode, origin, citations, utcNow);
        _messages.Add(message);
        UpdatedAt = utcNow;
        return message;
    }

    public void EnsureOwnedBy(Guid userId)
    {
        if (UserId != userId)
        {
            throw new DomainException(
                DomainErrorCodes.DatasetNotOwned,
                "The conversation does not belong to the current user.");
        }
    }

    private static string Truncate(string value)
    {
        if (value.Length <= AutoTitleLength)
        {
            return value.Length > MaxTitleLength ? value[..MaxTitleLength] : value;
        }

        // Prefer breaking on a word boundary so titles do not end mid-word.
        var candidate = value[..AutoTitleLength];
        var lastSpace = candidate.LastIndexOf(' ');
        if (lastSpace > AutoTitleLength / 2)
        {
            candidate = candidate[..lastSpace];
        }

        return candidate.TrimEnd() + "...";
    }
}
