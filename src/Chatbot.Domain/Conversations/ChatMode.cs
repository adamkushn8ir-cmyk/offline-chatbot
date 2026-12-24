namespace Chatbot.Domain.Conversations;

/// <summary>
/// How a reply was produced. Recorded on every assistant message so the
/// UI can honestly label the answer's origin rather than guessing.
/// </summary>
public enum ChatMode
{
    /// <summary>Answered from the model's general knowledge, no user data involved.</summary>
    General = 0,

    /// <summary>Answered with retrieved context from one or more of the user's datasets.</summary>
    Dataset = 1,

    /// <summary>Answered by the locally hosted model with no network access.</summary>
    Offline = 2,
}
