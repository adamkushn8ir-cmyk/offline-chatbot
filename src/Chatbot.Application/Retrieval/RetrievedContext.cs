using Chatbot.Domain.Conversations;

namespace Chatbot.Application.Retrieval;

/// <summary>
/// What retrieval produced for one question: the text handed to the model and the citations
/// that correspond to it, one-for-one.
/// </summary>
public sealed record RetrievedContext(
    string ContextText,
    IReadOnlyList<MessageCitation> Citations,
    IReadOnlyList<string> DatasetNames)
{
    public static readonly RetrievedContext Empty = new(string.Empty, [], []);

    public bool HasContent => Citations.Count > 0;
}
